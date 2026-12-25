using Kyberware.Crypto;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.Options;

using Npgsql;

using NpgsqlTypes;

namespace Kyberware.Control.Features.Webhooks;

/// <summary>
/// Keeps the signing keys of the instance in the <c>signing_keys</c> table, so that every replica signs
/// with the same key and publishes the same ones.
/// </summary>
/// <remarks>
/// <para>
/// The private half is encrypted with a key that the master secret gives. The public half of a key is
/// computed from its private half and never read from the row, so somebody who can write to the table, but
/// does not have the master secret, cannot make the instance publish a key of their own.
/// </para>
/// <para>
/// <c>is_current</c> marks the newest key of a purpose. That key signs from its <c>not_before</c>; until
/// then the key before it signs. The partial unique index <c>uq_signing_keys_current</c> refuses a second
/// one, also when two replicas store a key at the same time.
/// </para>
/// <para>
/// Plain SQL, because the callers are singletons and have no tenant in scope. The keys belong to the
/// instance: each statement names the rows without a tenant.
/// </para>
/// </remarks>
public sealed class PostgresSigningKeyStore : ISigningKeyStore
{
    private const int CommandTimeoutSeconds = 5;

    private const string LoadSql = """
        SELECT kid, algorithm, public_key, private_key_encrypted, not_before, not_after, is_current
        FROM signing_keys
        WHERE tenant_id IS NULL AND purpose = @purpose
        """;

    /// <summary>
    /// Removes the private halves that have no use left, ends the current key, and adds the new one. A key that
    /// signs again replaces its old row. <c>LEAST</c> ignores a null, and a window that ends earlier stays as
    /// it is.
    /// </summary>
    private const string SaveSql = """
        UPDATE signing_keys
        SET private_key_encrypted = NULL
        WHERE tenant_id IS NULL AND purpose = @purpose AND not_after < @now AND private_key_encrypted IS NOT NULL;

        UPDATE signing_keys
        SET is_current = false, not_after = LEAST(not_after, @replaced_not_after)
        WHERE tenant_id IS NULL AND purpose = @purpose AND is_current;

        DELETE FROM signing_keys
        WHERE tenant_id IS NULL AND purpose = @purpose AND kid = @kid;

        INSERT INTO signing_keys
            (kid, algorithm, public_key, private_key_encrypted, purpose, not_before, not_after, is_current)
        VALUES
            (@kid, @algorithm, @public_key, @private_key_encrypted, @purpose, @not_before, @not_after, true);
        """;

    private const string RetireSql = """
        UPDATE signing_keys
        SET is_current = false, not_after = LEAST(not_after, @not_after)
        WHERE tenant_id IS NULL AND kid = @kid
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider _timeProvider;
    private readonly WebhookSecretProtector _protector;

    /// <summary>Creates the store.</summary>
    /// <param name="dataSource">The primary connection pool.</param>
    /// <param name="crypto">Crypto options, read for the master secret.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public PostgresSigningKeyStore(
        NpgsqlDataSource dataSource,
        IOptions<CryptoOptions> crypto,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(crypto);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _dataSource = dataSource;
        _timeProvider = timeProvider;
        _protector = new WebhookSecretProtector(crypto, WebhookSecretProtector.SigningKeyLabel);
    }

    /// <inheritdoc />
    /// <remarks>A key whose private half does not open comes back without one.</remarks>
    public async ValueTask<IReadOnlyList<SigningKeyMaterial>> LoadAsync(string purpose, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);

        await using NpgsqlCommand command = _dataSource.CreateCommand(LoadSql);
        command.CommandTimeout = CommandTimeoutSeconds;
        command.Parameters.Add(Text("purpose", purpose));

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);
        List<SigningKeyMaterial> keys = [];

        while (await reader.ReadAsync(ct))
        {
            keys.Add(Read(reader, purpose));
        }

        return keys;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">The key is symmetric. It has no public half, so its row would
    /// hold the secret in plain text.</exception>
    public async ValueTask SaveAsync(SigningKeyMaterial material, DateTimeOffset replacedNotAfter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(material);

        if (string.Equals(material.AlgorithmId, SignatureAlgorithms.Hs256, StringComparison.Ordinal))
        {
            throw new ArgumentException("A symmetric key cannot be stored: it has no public half.", nameof(material));
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        byte[]? sealedPrivateKey = material.PrivateKey.Length > 0 ? _protector.Protect(material.PrivateKey) : null;

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);
        await using NpgsqlCommand command = new(SaveSql, connection, transaction) { CommandTimeout = CommandTimeoutSeconds };

        command.Parameters.Add(Instant("now", now));
        command.Parameters.Add(Instant("replaced_not_after", replacedNotAfter));
        command.Parameters.Add(Text("kid", material.Kid));
        command.Parameters.Add(Text("algorithm", material.AlgorithmId));
        command.Parameters.Add(Bytes("public_key", material.PublicKey));
        command.Parameters.Add(Bytes("private_key_encrypted", sealedPrivateKey));
        command.Parameters.Add(Text("purpose", material.Purpose));
        command.Parameters.Add(Instant("not_before", material.NotBefore ?? now));
        command.Parameters.Add(Instant("not_after", material.NotAfter));

        _ = await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask RetireAsync(string kid, DateTimeOffset notAfter, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(kid);

        await using NpgsqlCommand command = _dataSource.CreateCommand(RetireSql);
        command.CommandTimeout = CommandTimeoutSeconds;
        command.Parameters.Add(Text("kid", kid));
        command.Parameters.Add(Instant("not_after", notAfter));

        _ = await command.ExecuteNonQueryAsync(ct);
    }

    private static NpgsqlParameter Text(string name, string value) => new(name, NpgsqlDbType.Text) { Value = value };

    private static NpgsqlParameter Bytes(string name, byte[]? value) =>
        new(name, NpgsqlDbType.Bytea) { Value = (object?)value ?? DBNull.Value };

    private static NpgsqlParameter Instant(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = (object?)value ?? DBNull.Value };

    private SigningKeyMaterial Read(NpgsqlDataReader reader, string purpose)
    {
        string kid = reader.GetString(0);
        string algorithm = reader.GetString(1);
        byte[] publicKey = reader.GetFieldValue<byte[]>(2);
        byte[]? sealedPrivateKey = reader.IsDBNull(3) ? null : reader.GetFieldValue<byte[]>(3);

        if (_protector.TryUnprotect(sealedPrivateKey, out byte[] privateKey))
        {
            try
            {
                publicKey = SigningKeyFactory.FromOptions(new SigningKeyOptions
                {
                    Kid = kid,
                    Algorithm = algorithm,
                    PrivateKey = Convert.ToBase64String(privateKey),
                    Purpose = purpose,
                }).PublicKey;
            }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
            {
                // The row names another algorithm than the key was made for. It is not a key of ours.
                privateKey = [];
            }
        }

        return new SigningKeyMaterial
        {
            Kid = kid,
            AlgorithmId = algorithm,
            PublicKey = publicKey,
            PrivateKey = privateKey,
            Purpose = purpose,
            NotBefore = reader.GetFieldValue<DateTimeOffset>(4),
            NotAfter = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
            IsCurrent = reader.GetBoolean(6),
        };
    }
}
