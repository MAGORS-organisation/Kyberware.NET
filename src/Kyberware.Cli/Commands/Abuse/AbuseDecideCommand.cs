using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// <c>kyberware abuse decide &lt;report&gt;</c>: records the instance operator's decision on an abuse report
/// (<c>POST /api/v1/admin/abuse-reports/{id}/decision</c>) with its statement of reasons. A whole id is sent as
/// it is; a short form is looked up in the abuse queue first, which also tells the command the report's status,
/// note and link. Deciding never touches the link: an information line names the quarantine or release command.
/// </summary>
/// <remarks>
/// A decision can be repeated (the server only moves the decision time), so the write keeps the full retry
/// policy. When the report was read and already has this status and note, nothing is sent.
/// </remarks>
internal sealed class AbuseDecideCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Record a decision on an abuse report. Instance operator only.";

    /// <summary>The help text of the <c>&lt;report&gt;</c> argument.</summary>
    public const string ReportDescription = "The abuse report: its id or the last 8 characters of its id.";

    /// <summary>The message when neither <c>--decision</c> nor <c>--note</c> is given.</summary>
    internal const string NothingGiven = "Record the decision with --decision and its reasons with --note.";

    /// <summary>The hint of a 404 on the decision.</summary>
    internal const string NotFoundHint = ReportLookup.NotFoundHint;

    /// <summary>The <c>&lt;report&gt;</c> argument.</summary>
    private readonly Argument<string?> _report = new("report")
    {
        Description = ReportDescription,
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--decision &lt;decision&gt;</c>.</summary>
    private readonly Option<string?> _decision = new("--decision")
    {
        Description = "The decision: triaged (looked at, not closed yet), confirmed (well founded), rejected (not well founded) "
            + "or resolved (acted on and closed).",
        HelpName = "decision",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--note &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _note = new("--note")
    {
        Description = "What was decided and why, 1 to 4000 characters: the statement of reasons. The workspace that owns the link can read it.",
        HelpName = "text",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary>Creates the argument and options; <c>--decision</c> completes to the decisions.</summary>
    private AbuseDecideCommand()
    {
        _decision.CompletionSources.Add(ReportStatus.Decisions.ToArray());
    }

    /// <summary>Builds <c>kyberware abuse decide</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AbuseDecideCommand decide = new();
        Command command = new("decide", Description);
        command.Arguments.Add(decide._report);
        command.Options.Add(decide._decision);
        command.Options.Add(decide._note);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => decide.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>The hint when neither option is given, with the reference the user typed.</summary>
    /// <param name="reference">The trimmed reference; only hex digits and hyphens.</param>
    /// <returns>The hint.</returns>
    internal static string NothingGivenHint(string reference) =>
        "For example `kyberware abuse decide " + reference + " --decision confirmed --note \"The page imitates a bank login.\"`.";

    /// <summary>
    /// The information line after a decision: for <c>confirmed</c> the quarantine command, for <c>rejected</c> the
    /// release command, each with the report's link id when it is known; none for the other decisions.
    /// </summary>
    /// <param name="decision">The decision.</param>
    /// <param name="linkId">The reported link, or <see langword="null"/> when the report was not read.</param>
    /// <returns>The line, or <see langword="null"/>.</returns>
    internal static string? FollowUp(string decision, string? linkId)
    {
        string link = string.IsNullOrWhiteSpace(linkId) ? "<link-id>" : TerminalText.Reveal(linkId.Trim());
        return decision switch
        {
            ReportStatus.Confirmed =>
                "Deciding does not withdraw the link. Quarantine it with `kyberware abuse quarantine " + link + " --reason <text>`.",
            ReportStatus.Rejected =>
                "If the link was quarantined for this report, release it with `kyberware abuse release " + link + " --reason <text>`.",
            _ => null,
        };
    }

    /// <summary>Records the decision.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        ReportReference reference = AbuseInputs.ParseReport(parse.GetValue(_report));
        string? decisionText = parse.GetValue(_decision);
        string? noteText = parse.GetValue(_note);
        if (string.IsNullOrWhiteSpace(decisionText) && string.IsNullOrWhiteSpace(noteText))
        {
            throw new CliException(NothingGiven, ExitCodes.Usage, NothingGivenHint(reference.Text));
        }

        string decision = ReportStatus.ParseDecision(decisionText);
        string note = AbuseInputs.ParseNote(noteText);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        AbuseReportDetailResponse? report = null;
        Guid id;
        if (reference.Id is Guid whole)
        {
            id = whole;
        }
        else
        {
            ReportReader queue = new(api, AbuseApi.TriageQueue, ex => AccessDenied.InstanceOperator(OperatorActions.Decide, ex));
            report = await ReportLookup.FindAsync(queue, reference.Short ?? reference.Text, cancellationToken);
            id = report.Id;
        }

        string shortId = ShortId.Of(id);
        if (report is not null
            && string.Equals(report.Status, decision, StringComparison.Ordinal)
            && string.Equals(report.ResolutionNote?.Trim(), note, StringComparison.Ordinal))
        {
            WriteResult(context, new AbuseDecisionResult(id, decision, note, report.LinkId, report.Status, Recorded: false));
            context.Output.Info("Report " + shortId + " is already " + decision + " with this note, so nothing was sent.");
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(
                HttpMethod.Post,
                AbuseApi.Decision(id),
                new TriageDecisionRequest { Status = decision, ResolutionNote = note },
                IdempotencyKeys.New(),
                cancellationToken,
                WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.InstanceOperator(OperatorActions.Decide, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw new CliException(
                "There is no abuse report with the id " + id.ToString("D", CultureInfo.InvariantCulture) + ".",
                ExitCodes.NotFound,
                NotFoundHint,
                ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 400)
        {
            throw ProblemTranslator.WithInformativeDetail(ex);
        }

        WriteResult(context, new AbuseDecisionResult(id, decision, note, report?.LinkId, report?.Status, Recorded: true));
        if (report is null)
        {
            context.Output.Success("Report " + shortId + " is now " + decision + ".");
        }
        else if (string.Equals(report.Status, decision, StringComparison.Ordinal))
        {
            context.Output.Success("Report " + shortId + " stays " + decision + ", with the new note.");
        }
        else
        {
            context.Output.Success("Report " + shortId + " is now " + decision + " (it was " + TerminalText.Reveal(report.Status ?? string.Empty) + ").");
        }

        if (FollowUp(decision, report?.LinkId) is { } followUp)
        {
            context.Output.Info(followUp);
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// Writes the <see cref="AbuseDecisionResult"/> in the machine formats: the object in JSON and YAML, the fixed
    /// columns of <see cref="ReportColumns.DecisionCsv"/> in CSV. Writes nothing in the table format.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="result">The result.</param>
    private static void WriteResult(CliContext context, AbuseDecisionResult result)
    {
        switch (context.Output.Format)
        {
            case OutputFormat.Csv:
                AbuseDecisionResult[] rows = [result];
                context.Output.WriteList(rows, ReportColumns.DecisionCsv);
                break;
            case OutputFormat.Json or OutputFormat.Yaml:
                context.Output.WriteObject(result);
                break;
            default:
                break;
        }
    }
}
