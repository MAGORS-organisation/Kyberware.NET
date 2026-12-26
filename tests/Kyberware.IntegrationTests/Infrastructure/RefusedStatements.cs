using System.Collections.Concurrent;
using System.Diagnostics;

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

    private readonly ConcurrentQueue<string> _refusals = new();
    private readonly ActivityListener _listener;

    /// <summary>Starts to listen to the statements of this process.</summary>
    public RefusedStatements()
    {
        // The exception of Npgsql does not have the statement, but its trace does.
        _listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "Npgsql",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = Collect,
        };

        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>Fails the test when PostgreSQL refused a statement.</summary>
    public void AssertNone()
    {
        string[] refusals = [.. _refusals.Distinct(StringComparer.Ordinal)];

        Assert.True(
            refusals.Length == 0,
            "PostgreSQL refused a statement, because the role of its service has no right for it:\n  "
            + string.Join("\n  ", refusals) + "\n" + WhatToDo);
    }

    /// <inheritdoc />
    public void Dispose() => _listener.Dispose();

    private void Collect(Activity statement)
    {
        if (statement.GetTagItem("db.response.status_code") is not PostgresErrorCodes.InsufficientPrivilege)
        {
            return;
        }

        object? reason = statement.Events
            .SelectMany(static e => e.Tags)
            .FirstOrDefault(static tag => tag.Key == "exception.message")
            .Value;

        _refusals.Enqueue($"{reason}: {statement.GetTagItem("db.query.text") ?? statement.DisplayName}");
    }
}
