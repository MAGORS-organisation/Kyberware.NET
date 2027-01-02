using System.Security.Cryptography;
using System.Text;

using Kyberware.Persistence.Sql;

using Microsoft.EntityFrameworkCore.Storage;

using Npgsql;

using NpgsqlTypes;

namespace Kyberware.Persistence.Roles;

/// <summary>
/// Gives the edge node and the control plane PostgreSQL roles of their own, with only the rights that each one needs. The
/// migration bundle does this after the migrations, on each run.
/// </summary>
/// <remarks>
/// <para>
/// The role of the migration owns the tables. A service whose role is not named uses that role too, as in each release
/// before <c>1.0.0-b1</c>, and nothing changes for it.
/// </para>
/// <para>
/// A role that does not exist is created when the role of the migration may do this, for example with Docker Compose. In
/// all other cases, the operator creates it before. The password goes to the server only as a SCRAM verifier, because a
/// server can write each statement to its log.
/// </para>
/// </remarks>
public sealed class ServiceRoles
{
    /// <summary>Variable with the login of the control plane: a connection string, of which only the user name and the
    /// password count.</summary>
    public const string ControlVariable = "ConnectionStrings__PostgresControl";

    /// <summary>Variable with the login of the edge node, in the same form.</summary>
    public const string EdgeVariable = "ConnectionStrings__PostgresEdge";

    private readonly NpgsqlConnectionStringBuilder _owner;
    private readonly Login? _control;
    private readonly Login? _edge;
    private readonly TextWriter _output;

    /// <summary>Creates the step.</summary>
    /// <param name="ownerConnection">The connection string of the migration.</param>
    /// <param name="controlLogin">The value of <see cref="ControlVariable"/>, or <see langword="null"/>.</param>
    /// <param name="edgeLogin">The value of <see cref="EdgeVariable"/>, or <see langword="null"/>.</param>
    /// <param name="output">Receives what the step did, for the log of the bundle.</param>
    public ServiceRoles(string ownerConnection, string? controlLogin, string? edgeLogin, TextWriter output)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnection);
        ArgumentNullException.ThrowIfNull(output);

        _owner = new NpgsqlConnectionStringBuilder(ownerConnection);
        _control = Login.Parse("control plane", ControlVariable, controlLogin);
        _edge = Login.Parse("edge node", EdgeVariable, edgeLogin);
        _output = output;
    }

    /// <summary>Creates the roles that are missing, and sets the rights of both roles.</summary>
    /// <param name="context">The context of the migration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the rights are in force.</returns>
    /// <exception cref="InvalidOperationException">A role cannot be used. The message says why.</exception>
    public async Task ApplyAsync(DbContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // With no pending migration, the migrator calls this in its transaction. After one, its transaction has ended.
        await using IDbContextTransaction? transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken)
            : null;

        var connection = (NpgsqlConnection)context.Database.GetDbConnection();
        connection.Notice += PrintNotice;

        try
        {
            await ExecuteAsync(connection, KyberwareRoleScripts.FixSearchPath, cancellationToken);

            Login? control = await PrepareAsync(connection, _control, cancellationToken);
            Login? edge = await PrepareAsync(connection, _edge, cancellationToken);

            if (control is not null && control.Role == edge?.Role)
            {
                throw new InvalidOperationException(
                    $"{ControlVariable} and {EdgeVariable} name the same role {edge.Role}. Give each service a role of its own.");
            }

            await SetAsync(connection, "kyberware.control_role", control?.Role, cancellationToken);
            await SetAsync(connection, "kyberware.edge_role", edge?.Role, cancellationToken);
            await SetAsync(connection, "kyberware.platform_of", KyberwareAnalyticsScripts.PlatformOf, cancellationToken);
            await ExecuteAsync(connection, KyberwareRoleScripts.SetRights, cancellationToken);
        }
        finally
        {
            connection.Notice -= PrintNotice;
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Makes sure that the role of a service exists, that it is an ordinary role, and that its password is correct.
    /// </summary>
    /// <returns>The login, or <see langword="null"/> when the service uses the role of the migration.</returns>
    private async Task<Login?> PrepareAsync(NpgsqlConnection connection, Login? login, CancellationToken cancellationToken)
    {
        if (login is null)
        {
            return null;
        }

        RoleState state = await ReadStateAsync(connection, login.Role, cancellationToken);

        if (state.IsOwner)
        {
            if (login.Password is not null && login.Password != _owner.Password)
            {
                throw new InvalidOperationException(
                    $"{login.Variable} names the role {login.Role} of the migration, but with another password. Set the user name "
                    + $"of the {login.Service} too.");
            }

            _output.WriteLine($"The {login.Service} uses the role {login.Role} of the migration, which owns the tables.");
            return null;
        }

        if (!state.Exists)
        {
            await CreateAsync(connection, login, state, cancellationToken);
        }
        else if (state.IsPrivileged)
        {
            throw new InvalidOperationException(
                $"The role {login.Role} of {login.Variable} can do more than a service may do. It, or a role that it is a member of, "
                + "has SUPERUSER, CREATEROLE, CREATEDB, REPLICATION, or BYPASSRLS, or it is a member of the role of the migration. "
                + $"Use an ordinary role for the {login.Service}.");
        }
        else if (!state.MaySignIn)
        {
            throw new InvalidOperationException(
                $"The role {login.Role} of {login.Variable} may not sign in. Ask an administrator of the PostgreSQL server to run: "
                + $"ALTER ROLE {Quote(login.Role)} LOGIN;");
        }
        else if (login.Password is not null)
        {
            await CheckPasswordAsync(connection, login, state, cancellationToken);
        }

        _output.WriteLine($"The {login.Service} uses the role {login.Role}.");
        return login;
    }

    private static async Task CreateAsync(NpgsqlConnection connection, Login login, RoleState state, CancellationToken cancellationToken)
    {
        if (!state.MayCreateRoles || login.Password is null)
        {
            throw new InvalidOperationException(
                $"The role {login.Role} of {login.Variable} does not exist, and the migration cannot create it. Ask an administrator "
                + $"of the PostgreSQL server to run: CREATE ROLE {Quote(login.Role)} LOGIN PASSWORD '...';");
        }

        await SetPasswordAsync(connection, login, cancellationToken);
    }

    /// <summary>Signs in as the role, on the server of the migration, so that a wrong password shows here and not in the service.</summary>
    private async Task CheckPasswordAsync(NpgsqlConnection connection, Login login, RoleState state, CancellationToken cancellationToken)
    {
        NpgsqlConnectionStringBuilder attempt = new(connection.ConnectionString)
        {
            Username = login.Role,
            Password = login.Password,
            Pooling = false,
        };

        try
        {
            await using NpgsqlConnection probe = new(attempt.ConnectionString);
            await probe.OpenAsync(cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InvalidPassword)
        {
            if (!state.IsManaged || !state.MayCreateRoles)
            {
                throw new InvalidOperationException(
                    $"PostgreSQL refuses the password of the role {login.Role} in {login.Variable}.", exception);
            }

            await SetPasswordAsync(connection, login, cancellationToken);
            _output.WriteLine($"The role {login.Role} gets the new password.");
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            // The password is correct. Only the right to connect to this database is missing, and the script gives it.
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            // This says nothing about the password. For example, a server can let this role in only from other addresses.
            _output.WriteLine($"The password of the role {login.Role} was not checked: {exception.Message}");
        }
    }

    private static async Task SetPasswordAsync(NpgsqlConnection connection, Login login, CancellationToken cancellationToken)
    {
        await SetAsync(connection, "kyberware.role", login.Role, cancellationToken);
        await SetAsync(connection, "kyberware.role_verifier", ScramVerifier(login.Password!), cancellationToken);
        await SetAsync(connection, "kyberware.role_note", $"{Mark(connection)}role of the {login.Service}. The migration created it and sets its password.", cancellationToken);
        await ExecuteAsync(connection, KyberwareRoleScripts.CreateRole, cancellationToken);
    }

    /// <summary>
    /// The start of the comment on a role that the bundle created. Only the password of such a role changes. A role belongs to
    /// the whole server, so the mark names the database: another installation on this server can have a role with the same name.
    /// </summary>
    private static string Mark(NpgsqlConnection connection) => $"Kyberware (database {connection.Database}): ";

    private static async Task<RoleState> ReadStateAsync(NpgsqlConnection connection, string role, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT me.rolname = $1 AS is_owner,
                   me.rolsuper OR me.rolcreaterole AS may_create_roles,
                   r.oid IS NOT NULL AS "exists",
                   coalesce(r.rolcanlogin, false) AS may_sign_in,
                   -- A member does not inherit an attribute, but it can change to the role that has it (SET ROLE).
                   EXISTS (SELECT FROM pg_roles p
                            WHERE pg_has_role(r.oid, p.oid, 'MEMBER')
                              AND (p.oid = me.oid OR p.rolsuper OR p.rolcreaterole OR p.rolcreatedb OR p.rolreplication OR p.rolbypassrls)) AS is_privileged,
                   coalesce(starts_with(shobj_description(r.oid, 'pg_authid'), $2), false) AS is_managed
              FROM pg_roles me
              LEFT JOIN pg_roles r ON r.rolname = $1
             WHERE me.rolname = current_user
            """;
        command.Parameters.Add(new NpgsqlParameter { Value = role, NpgsqlDbType = NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter { Value = Mark(connection), NpgsqlDbType = NpgsqlDbType.Text });

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        _ = await reader.ReadAsync(cancellationToken);

        return new RoleState(
            IsOwner: reader.GetBoolean(0),
            MayCreateRoles: reader.GetBoolean(1),
            Exists: reader.GetBoolean(2),
            MaySignIn: reader.GetBoolean(3),
            IsPrivileged: reader.GetBoolean(4),
            IsManaged: reader.GetBoolean(5));
    }

    /// <summary>Gives a value to the scripts, until the end of the transaction.</summary>
    private static async Task SetAsync(NpgsqlConnection connection, string name, string? value, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT set_config($1, $2, true)";
        command.Parameters.Add(new NpgsqlParameter { Value = name });
        command.Parameters.Add(new NpgsqlParameter { Value = value ?? string.Empty });
        _ = await command.ExecuteScalarAsync(cancellationToken);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string script, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // The script is a constant of this assembly.
        command.CommandText = script;
#pragma warning restore CA2100
        _ = await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string Quote(string role) => $"\"{role.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private void PrintNotice(object sender, NpgsqlNoticeEventArgs arguments) =>
        _output.WriteLine($"{arguments.Notice.Severity}: {arguments.Notice.MessageText}");

    /// <summary>
    /// What PostgreSQL stores for a password (RFC 5803). With it, a person can check a password, but not sign in.
    /// </summary>
    private static string ScramVerifier(string password)
    {
        const int Iterations = 4096;

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
        byte[] storedKey = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
        byte[] serverKey = HMACSHA256.HashData(salted, "Server Key"u8);

        return $"SCRAM-SHA-256${Iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }

    /// <summary>What the server says about the role of a service, and about the role of the migration.</summary>
    /// <param name="IsOwner">It is the role of the migration, which owns the tables.</param>
    /// <param name="MayCreateRoles">The role of the migration can create a role and change its password.</param>
    /// <param name="Exists">The server has the role.</param>
    /// <param name="MaySignIn">It has <c>LOGIN</c>.</param>
    /// <param name="IsPrivileged">It has an attribute or a membership that no service needs, for example <c>SUPERUSER</c>.</param>
    /// <param name="IsManaged">The bundle created it for this database, and its comment says so.</param>
    private sealed record RoleState(
        bool IsOwner, bool MayCreateRoles, bool Exists, bool MaySignIn, bool IsPrivileged, bool IsManaged);

    /// <summary>The role with which a service signs in.</summary>
    private sealed record Login(string Service, string Variable, string Role, string? Password)
    {
        public static Login? Parse(string service, string variable, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            NpgsqlConnectionStringBuilder parsed;

            try
            {
                parsed = new NpgsqlConnectionStringBuilder(value);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidOperationException($"{variable} is not a connection string.", exception);
            }

            // Docker Compose always sends both keys, and an installation with one role leaves both empty.
            if (string.IsNullOrEmpty(parsed.Username) && string.IsNullOrEmpty(parsed.Password))
            {
                return null;
            }

            if (string.IsNullOrEmpty(parsed.Username))
            {
                throw new InvalidOperationException(
                    $"{variable} has a password, but no user name. Set the role and the password of the {service}, or none of them.");
            }

            // "Password=" without a value is a variable that is not set. A connection string without this key is correct: the
            // service then signs in without a password, for example with a certificate or through a proxy.
            if (string.IsNullOrEmpty(parsed.Password) && value.Split(';').Any(IsEmptyPassword))
            {
                throw new InvalidOperationException(
                    $"{variable} names the role {parsed.Username}, but has no password. Set the role and the password of the {service}, "
                    + "or none of them.");
            }

            // PostgreSQL normalizes a password before it computes the verifier. For these characters, that changes nothing.
            if (parsed.Password is { } password && password.AsSpan().ContainsAnyExceptInRange(' ', '~'))
            {
                throw new InvalidOperationException($"The password in {variable} can have only printable ASCII characters.");
            }

            return new Login(service, variable, parsed.Username, string.IsNullOrEmpty(parsed.Password) ? null : parsed.Password);
        }

        private static bool IsEmptyPassword(string part) =>
            part.Replace(" ", string.Empty, StringComparison.Ordinal).Equals("Password=", StringComparison.OrdinalIgnoreCase);
    }
}
