using Kyberware.Cli.Credentials;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// The statuses of an abuse report, as the server stores them (lower case English words). Reports that
/// are <see cref="New"/>, <see cref="Triaged"/> or <see cref="Confirmed"/> are open; <see cref="Rejected"/>
/// and <see cref="Resolved"/> ones are closed, which is the server's own line: a link cannot be deleted
/// while a report on it is open.
/// </summary>
internal static class ReportStatus
{
    /// <summary>A report nobody has looked at yet.</summary>
    public const string New = "new";

    /// <summary>A report that was looked at and is not closed yet.</summary>
    public const string Triaged = "triaged";

    /// <summary>A report found well founded.</summary>
    public const string Confirmed = "confirmed";

    /// <summary>A report found not well founded; closed.</summary>
    public const string Rejected = "rejected";

    /// <summary>A report that was acted on and closed.</summary>
    public const string Resolved = "resolved";

    /// <summary>The message when <c>--decision</c> is missing.</summary>
    internal const string DecisionMissing = "Choose the decision with --decision triaged, confirmed, rejected or resolved.";

    /// <summary>The message for <c>--decision new</c>.</summary>
    internal const string DecisionNew = "A report cannot be set back to new. Use triaged, confirmed, rejected or resolved.";

    /// <summary>Every status, in the order the lists read them: new, triaged, confirmed, rejected, resolved.</summary>
    public static IReadOnlyList<string> All { get; } = [New, Triaged, Confirmed, Rejected, Resolved];

    /// <summary>The open statuses: new, triaged, confirmed.</summary>
    public static IReadOnlyList<string> Open { get; } = [New, Triaged, Confirmed];

    /// <summary>The closed statuses: rejected, resolved.</summary>
    public static IReadOnlyList<string> Closed { get; } = [Rejected, Resolved];

    /// <summary>The statuses a decision may set: triaged, confirmed, rejected, resolved (never new).</summary>
    public static IReadOnlyList<string> Decisions { get; } = [Triaged, Confirmed, Rejected, Resolved];

    /// <summary>Reads <c>--status</c> of the report lists: trimmed, in lower case, one of <see cref="All"/>.</summary>
    /// <param name="text">The value as typed.</param>
    /// <returns>The status, in lower case.</returns>
    /// <exception cref="CliException">
    /// <c>"&lt;x&gt;" is not a known status. Use one of: new, triaged, confirmed, rejected, resolved.</c>, the
    /// value redacted (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static string ParseFilter(string? text)
    {
        string status = (text ?? string.Empty).Trim().ToLowerInvariant();
        if (All.Contains(status, StringComparer.Ordinal))
        {
            return status;
        }

        throw new CliException(
            Echo(text) + " is not a known status. Use one of: " + string.Join(", ", All) + ".",
            ExitCodes.Usage);
    }

    /// <summary>Reads <c>--decision</c> of <c>kyberware abuse decide</c>: trimmed, in lower case, one of <see cref="Decisions"/>.</summary>
    /// <param name="text">The value as typed, or <see langword="null"/> when the option was not given.</param>
    /// <returns>The decision, in lower case.</returns>
    /// <exception cref="CliException">
    /// The value is missing or blank, is <c>new</c> (ignoring case), or names no decision (exit code
    /// <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static string ParseDecision(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new CliException(DecisionMissing, ExitCodes.Usage);
        }

        string decision = text.Trim().ToLowerInvariant();
        if (string.Equals(decision, New, StringComparison.Ordinal))
        {
            throw new CliException(DecisionNew, ExitCodes.Usage);
        }

        if (Decisions.Contains(decision, StringComparer.Ordinal))
        {
            return decision;
        }

        throw new CliException(
            Echo(text) + " is not a decision. Use triaged, confirmed, rejected or resolved.",
            ExitCodes.Usage);
    }

    /// <summary>A typed value in quotes for a message: trimmed, keys and tokens redacted, nothing invisible.</summary>
    /// <param name="text">The value as typed.</param>
    /// <returns>For example <c>"done"</c>.</returns>
    private static string Echo(string? text) =>
        "\"" + TerminalText.Reveal(ApiKeyShape.RedactKeys((text ?? string.Empty).Trim())) + "\"";
}
