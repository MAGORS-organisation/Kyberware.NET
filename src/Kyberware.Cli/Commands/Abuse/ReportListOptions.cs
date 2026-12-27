using System.CommandLine;

using Kyberware.Cli.Abuse;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// The options of both report lists, <c>kyberware abuse reports</c> and <c>kyberware abuse queue</c>:
/// <c>--status</c>, <c>--all</c> and <c>--limit</c>. Without options the lists read the open reports; the
/// server lists each status oldest first, so <c>--limit</c> counts per status.
/// </summary>
internal sealed class ReportListOptions
{
    /// <summary>The message when <c>--all</c> and <c>--status</c> are both given.</summary>
    internal const string AllWithStatus = "Use either --all or --status, not both.";

    /// <summary>The message for a <c>--limit</c> outside 1 to 10000.</summary>
    internal const string LimitOutOfRange = "--limit must be between 1 and 10000.";

    /// <summary>Creates the options with their help texts; <c>--status</c> completes to every status.</summary>
    public ReportListOptions()
    {
        Status = new Option<string?>("--status")
        {
            Description = "List only the reports with this status: new, triaged, confirmed, rejected or resolved. "
                + "Default: the open ones, new, triaged and confirmed.",
            HelpName = "status",
            Arity = ArgumentArity.ExactlyOne,
        };
        Status.CompletionSources.Add(ReportStatus.All.ToArray());

        All = new Option<bool>("--all")
        {
            Description = "List the reports of every status, also the closed ones (rejected and resolved).",
        };

        Limit = new Option<int?>("--limit")
        {
            Description = "How many reports to read per status, 1 to 10000. The server lists the oldest first. Default: 200.",
            HelpName = "n",
        };
    }

    /// <summary><c>--status &lt;status&gt;</c>: one status.</summary>
    public Option<string?> Status { get; }

    /// <summary><c>--all</c>: every status, also the closed ones.</summary>
    public Option<bool> All { get; }

    /// <summary><c>--limit &lt;n&gt;</c>: the reports read per status.</summary>
    public Option<int?> Limit { get; }

    /// <summary>Adds <c>--status</c>, <c>--all</c> and <c>--limit</c> to a command, in this order.</summary>
    /// <param name="command">The list command.</param>
    public void AddTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Options.Add(Status);
        command.Options.Add(All);
        command.Options.Add(Limit);
    }

    /// <summary>
    /// Reads the selection, without any request: <c>--all</c> with <c>--status</c>, then <c>--status</c>, then
    /// <c>--limit</c> are checked in this order.
    /// </summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns>
    /// The open statuses without options, the one status of <c>--status</c>, or every status with <c>--all</c>;
    /// <c>--limit</c> or <see cref="AbuseApi.DefaultLimit"/> reports per status.
    /// </returns>
    /// <exception cref="CliException">An option is not valid (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public ReportSelection Read(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);

        string? status = parse.GetValue(Status);
        bool all = parse.GetValue(All);
        int? limit = parse.GetValue(Limit);

        if (all && status is not null)
        {
            throw new CliException(AllWithStatus, ExitCodes.Usage);
        }

        string? parsed = status is null ? null : ReportStatus.ParseFilter(status);

        if (limit is int given && (given < 1 || given > AbuseApi.MaxLimit))
        {
            throw new CliException(LimitOutOfRange, ExitCodes.Usage);
        }

        int perStatus = limit ?? AbuseApi.DefaultLimit;
        return parsed is not null
            ? new ReportSelection(ReportScope.One, parsed, perStatus)
            : new ReportSelection(all ? ReportScope.All : ReportScope.Open, null, perStatus);
    }
}
