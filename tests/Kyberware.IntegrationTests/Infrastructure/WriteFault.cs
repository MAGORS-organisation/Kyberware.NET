using System.Globalization;

using Npgsql;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// Makes the database fail the inserts of chosen rows into one table until disposed.
/// </summary>
/// <remarks>
/// <para>
/// A refused insert stands in for a crash between two writes that belong together. Code that makes
/// both in one transaction rolls the first one back; code that makes them one after the other leaves
/// half of the change behind.
/// </para>
/// <para>
/// A transient failure stands in for a broken connection or a lost deadlock. The execution strategy
/// replays the whole transaction after it, so it shows whether an attempt starts from the database
/// or from what the failed attempt left in memory.
/// </para>
/// </remarks>
public sealed class WriteFault : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly string _table;
    private readonly string _name;

    private WriteFault(NpgsqlDataSource dataSource, string table, string name)
    {
        _dataSource = dataSource;
        _table = table;
        _name = name;
    }

    /// <summary>Refuses every matching insert.</summary>
    /// <param name="dataSource">The test database.</param>
    /// <param name="table">The table to watch.</param>
    /// <param name="condition">A condition on <c>NEW</c>, written by the test.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A handle that stops the refusal when disposed.</returns>
    public static Task<WriteFault> RefuseInsertsAsync(
        NpgsqlDataSource dataSource,
        string table,
        string condition,
        CancellationToken cancellationToken) =>
        BeginAsync(
            dataSource,
            table,
            condition,
            static _ => "RAISE EXCEPTION 'row refused by the test';",
            cancellationToken);

    /// <summary>Fails the first matching insert with an error the execution strategy retries.</summary>
    /// <param name="dataSource">The test database.</param>
    /// <param name="table">The table to watch.</param>
    /// <param name="condition">A condition on <c>NEW</c>, written by the test.</param>
    /// <param name="sqlState">A transient SQLSTATE from <see cref="PostgresErrorCodes"/>. The choice
    /// matters: EF Core reports a deadlock as a <c>DbUpdateConcurrencyException</c> and any other
    /// transient error as a plain <c>DbUpdateException</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A handle that removes the fault when disposed.</returns>
    /// <remarks>
    /// The attempts are counted by a sequence, because <c>nextval</c> is the one write a rollback
    /// does not undo.
    /// </remarks>
    public static Task<WriteFault> FailFirstInsertAsync(
        NpgsqlDataSource dataSource,
        string table,
        string condition,
        string sqlState,
        CancellationToken cancellationToken) =>
        BeginAsync(
            dataSource,
            table,
            condition,
            name =>
                "IF nextval('" + name + "') = 1 THEN "
                + "RAISE EXCEPTION 'transient failure injected by the test' USING ERRCODE = '" + sqlState + "'; "
                + "END IF; RETURN NEW;",
            cancellationToken);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _ = await Sql.ExecuteAsync(_dataSource, "DROP TRIGGER IF EXISTS " + _name + " ON " + _table);
        _ = await Sql.ExecuteAsync(_dataSource, "DROP FUNCTION IF EXISTS " + _name + "()");
        _ = await Sql.ExecuteAsync(_dataSource, "DROP SEQUENCE IF EXISTS " + _name);
    }

    private static async Task<WriteFault> BeginAsync(
        NpgsqlDataSource dataSource,
        string table,
        string condition,
        Func<string, string> body,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(condition);

        string name = "kyb_test_fault_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

        _ = await Sql.ExecuteAsync(dataSource, "CREATE SEQUENCE " + name, cancellationToken: cancellationToken);

        // With the rights of its owner: the role of the service that writes the row has no right on the sequence.
        _ = await Sql.ExecuteAsync(
            dataSource,
            "CREATE FUNCTION " + name + "() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $fn$ BEGIN " + body(name) + " END $fn$",
            cancellationToken: cancellationToken);

        _ = await Sql.ExecuteAsync(
            dataSource,
            "CREATE TRIGGER " + name + " BEFORE INSERT ON " + table
                + " FOR EACH ROW WHEN (" + condition + ") EXECUTE FUNCTION " + name + "()",
            cancellationToken: cancellationToken);

        return new WriteFault(dataSource, table, name);
    }
}
