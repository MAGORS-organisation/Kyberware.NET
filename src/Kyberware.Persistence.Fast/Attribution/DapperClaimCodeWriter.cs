using System.Data;

using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Persistence.Fast.Configuration;

using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Kyberware.Persistence.Fast.Attribution;

/// <summary>
/// Writes issued claim codes to Postgres using parameterized SQL.
/// </summary>
public sealed class DapperClaimCodeWriter : IClaimCodeWriter
{
    // A code is six letters, so the same code is eventually issued twice. When the earlier row is
    // spent (expired or consumed) the new click takes it over; skipping the insert instead would
    // leave the person who was just shown this code holding one that redeems as "expired". A row
    // that is still live is left alone: the statement then affects no row, and the writer reports
    // that, so the caller draws another code instead of showing one that redeems as somebody else's
    // click.
    //
    // SET has the parameters and not EXCLUDED: PostgreSQL asks for the right to read each column of
    // EXCLUDED, and the role of the edge node must not read which click or link a code belongs to.
    private const string InsertSql = """
        INSERT INTO claim_codes (id, tenant_id, code_hash, click_id, link_id, expires_at, created_at)
        VALUES (@id, @tenant_id, @code_hash, @click_id, @link_id, @expires_at, @created_at)
        ON CONFLICT (tenant_id, code_hash) DO UPDATE
            SET click_id = @click_id,
                link_id = @link_id,
                expires_at = @expires_at,
                created_at = @created_at,
                consumed_at = NULL
          WHERE claim_codes.consumed_at IS NOT NULL
             OR claim_codes.expires_at <= @created_at
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly int _commandTimeoutSeconds;

    /// <summary>Creates the writer.</summary>
    public DapperClaimCodeWriter(NpgsqlDataSource dataSource, FastPersistenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(options);

        _dataSource = dataSource;
        _commandTimeoutSeconds = options.CommandTimeoutSeconds;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryWriteAsync(ClaimCodeRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = connection.CreateCommand();

        command.CommandText = InsertSql;
        command.CommandTimeout = _commandTimeoutSeconds;

        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id == Guid.Empty ? Guid.CreateVersion7() : record.Id });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = record.TenantId });
        command.Parameters.Add(new NpgsqlParameter("code_hash", NpgsqlDbType.Bytea) { Value = record.CodeHash });
        command.Parameters.Add(new NpgsqlParameter("click_id", NpgsqlDbType.Text) { Value = (object?)record.ClickId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("link_id", NpgsqlDbType.Bigint) { Value = (object?)record.LinkId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("expires_at", NpgsqlDbType.TimestampTz) { Value = record.ExpiresAt });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = record.CreatedAt });

        // One row for an insert or a takeover of a spent row; none when a live row kept the code.
        int written = await command.ExecuteNonQueryAsync(cancellationToken);

        return written == 1;
    }
}
