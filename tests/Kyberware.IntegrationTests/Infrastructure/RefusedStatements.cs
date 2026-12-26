using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

using Npgsql;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// Finds the statements that PostgreSQL refuses, because the role of a service has no right for them.
/// </summary>
/// <remarks>
/// A refusal is easy to miss. A worker writes it to its log and tries again later, and the edge node shows its page without
/// the claim code. In the other cases a test fails, but it shows a status of 500 and not the reason. Thus each test looks
/// here after its hosts have stopped, and the failure has the statement and the steps for its author.
/// </remarks>
public sealed class RefusedStatements : IDisposable
{
    /// <summary>The steps for the author of a new table or of a new statement.</summary>
    public const string WhatToDo =
        "If a service needs it, add the right to the list in KyberwareRoleScripts.SetRights "
        + "(src/Kyberware.Persistence/Sql/KyberwareRoleScripts.cs): the service ('edge' or 'control'), the table, and only the "
        + "rights that the statements of the service use. SELECT with FOR UPDATE or FOR SHARE needs UPDATE too. The migration "
        + "bundle sets the rights of the list on each run, so a new right needs no migration. The rules are in docs/arch.md, "
        + "section 5, \"Database roles\".";

    private readonly ConcurrentDictionary<PostgresException, string?> _refusals = new();
    private readonly ActivityListener _listener;

    /// <summary>Starts to look at the statements of this process.</summary>
    public RefusedStatements()
    {
        // With a listener, Npgsql makes a trace of each command, and the trace has the text of the command.
        _listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "Npgsql",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };

        ActivitySource.AddActivityListener(_listener);

        // The trace alone is not sufficient. It ends with the first result of a command, and EF Core sends more than one
        // statement in a command: a later one of them can be refused, and the trace does not show it.
        AppDomain.CurrentDomain.FirstChanceException += Collect;
    }

    /// <summary>Fails the test when PostgreSQL refused a statement.</summary>
    public void AssertNone()
    {
        string[] refusals =
        [
            .. _refusals
                .Select(static refusal => $"{refusal.Key.MessageText}: {Text(refusal.Key) ?? refusal.Value ?? "(no text)"}")
                .Distinct(StringComparer.Ordinal),
        ];

        Assert.True(
            refusals.Length == 0,
            "PostgreSQL refused a statement, because the role of its service has no right for it:\n  "
            + string.Join("\n  ", refusals) + "\n" + WhatToDo);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        AppDomain.CurrentDomain.FirstChanceException -= Collect;
        _listener.Dispose();
    }

    /// <summary>
    /// The command, from Npgsql. The connections of the services ask for it (<c>Include Failed Batched Command</c>), but
    /// there is none for a <c>COPY</c>, and it is empty for a command with parameters by position.
    /// </summary>
    private static string? Text(PostgresException refusal) =>
        string.IsNullOrEmpty(refusal.BatchCommand?.CommandText) ? null : refusal.BatchCommand.CommandText;

    /// <summary>Remembers an exception when it is thrown, thus also one that a worker catches. Each new throw comes here again.</summary>
    private void Collect(object? sender, FirstChanceExceptionEventArgs arguments)
    {
        if (arguments.Exception is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege } refusal)
        {
            _ = _refusals.TryAdd(refusal, Activity.Current?.GetTagItem("db.query.text") as string);
        }
    }
}
