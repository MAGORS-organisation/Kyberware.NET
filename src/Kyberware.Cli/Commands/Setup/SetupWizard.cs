using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// One run of <c>kyberware setup</c>: reads the workspace, runs the five steps in order
/// (<see cref="SetupDomainStep"/>, <see cref="SetupDnsStep"/>, <see cref="SetupAppStep"/>,
/// <see cref="SetupLinkStep"/>, <see cref="SetupSdkStep"/>), then reads the workspace again and shows
/// the setup checklist. It holds what the steps share: the domains and apps as they are now and the
/// domain the steps work on.
/// </summary>
/// <remarks>
/// <para>
/// The domain the steps work on, <see cref="Domain"/>, starts as
/// <see cref="SetupChecklist.SetupDomain"/> and is always the latest answer of the server: a write's
/// answer or the domain read again after its DNS ownership check. Every step decides on it.
/// </para>
/// <para>
/// A step that is already done prints <c>✓ &lt;Label&gt;: &lt;checklist text&gt;</c>. Every write sends a
/// new <c>Idempotency-Key</c>; a 403 on a write stops with the matching <c>AccessDenied</c> failure, a
/// 400, 409 or 422 on the value just asked prints the translated error and asks again, and any other
/// error stops setup with the translator's exit code.
/// </para>
/// </remarks>
internal sealed class SetupWizard
{
    /// <summary>The heading of the run.</summary>
    public const string Heading = "Kyberware setup";

    /// <summary>The information line after the heading that lists the steps.</summary>
    public const string StepsInfo = "Steps: domain, DNS check, app, first link, SDK key (optional). Steps that are done are skipped.";

    /// <summary>The information line after the heading on how to stop.</summary>
    public const string StopInfo =
        "Press Ctrl+C at any question to stop. What is done stays done; run `kyberware setup` again to continue.";

    /// <summary>The heading of the checklist at the end.</summary>
    public const string ChecklistHeading = "Setup";

    /// <summary>The information line after the checklist at the end.</summary>
    public const string StatusInfo = "See what needs attention: `kyberware status`";

    /// <summary>The profile of the run, for the server in the heading.</summary>
    private readonly ResolvedProfile _profile;

    /// <summary>What the first read found, once it was made.</summary>
    private WorkspaceSnapshot? _snapshot;

    /// <summary>Creates the run.</summary>
    /// <param name="context">The context of the invocation, at a terminal and in the table format.</param>
    /// <param name="profile">The resolved profile with its credential.</param>
    /// <param name="api">The API client of the profile.</param>
    public SetupWizard(CliContext context, ResolvedProfile profile, KyberwareApiClient api)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(api);

        Context = context;
        _profile = profile;
        Api = api;
        DomainResolver = new DomainResolver(api, AccessDenied.ChangeDomains);
    }

    /// <summary>The context of the invocation.</summary>
    public CliContext Context { get; }

    /// <summary>The API client.</summary>
    public KyberwareApiClient Api { get; }

    /// <summary>The output, in the table format.</summary>
    public IOutputWriter Output => Context.Output;

    /// <summary>Asks the questions.</summary>
    public IUserPrompt Prompt => Context.Prompt;

    /// <summary>
    /// The domain resolver of the run, with <see cref="AccessDenied.ChangeDomains"/> as its forbidden
    /// factory: adding a domain reads its list through it, and the DNS ownership check reads the domain
    /// again through it.
    /// </summary>
    public DomainResolver DomainResolver { get; }

    /// <summary>The domains of the workspace as they are now, in list order (by host).</summary>
    public List<DomainResponse> Domains { get; } = [];

    /// <summary>The apps of the workspace as they are now: the listed ones in list order, then those added.</summary>
    public List<AppResponse> Apps { get; } = [];

    /// <summary>The domain the steps work on, the latest answer of the server; <see langword="null"/> while there is none.</summary>
    public DomainResponse? Domain { get; private set; }

    /// <summary>What the first read found.</summary>
    /// <exception cref="InvalidOperationException">The run has not read the workspace yet.</exception>
    public WorkspaceSnapshot Snapshot => _snapshot ?? throw new InvalidOperationException("The workspace has not been read yet.");

    /// <summary>
    /// The first read with the domains and apps as they are now, so the checklist texts of the steps
    /// (<see cref="SetupChecklist"/>) describe the current state.
    /// </summary>
    public WorkspaceSnapshot Current => Snapshot with
    {
        Domains = new Readout<IReadOnlyList<DomainResponse>>(ReadoutState.Read, [.. Domains], null),
        Apps = new Readout<IReadOnlyList<AppResponse>>(ReadoutState.Read, [.. Apps], null),
    };

    /// <summary>
    /// Whether a refusal concerns the value just asked, so the question is asked again: 400, 409 or 422.
    /// </summary>
    /// <param name="exception">The refusal.</param>
    /// <returns><see langword="true"/> for 400, 409 and 422.</returns>
    public static bool IsRejection(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.StatusCode is 400 or 409 or 422;
    }

    /// <summary>Whether a refusal has a problem type.</summary>
    /// <param name="exception">The refusal.</param>
    /// <param name="type">The problem type, a value of <see cref="ProblemCodes"/>.</param>
    /// <returns><see langword="true"/> when the problem document carries the type.</returns>
    public static bool IsProblem(KyberwareApiException exception, string type)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return string.Equals(exception.Problem?.Type, type, StringComparison.Ordinal);
    }

    /// <summary>Whether an app is of a platform, ignoring case and surrounding spaces.</summary>
    /// <param name="app">The app.</param>
    /// <param name="platform">The platform, <see cref="AppInputs.Ios"/> or <see cref="AppInputs.Android"/>.</param>
    /// <returns><see langword="true"/> for an app of the platform.</returns>
    public static bool IsPlatform(AppResponse app, string platform)
    {
        ArgumentNullException.ThrowIfNull(app);
        return string.Equals((app.Platform ?? string.Empty).Trim(), platform, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether an app is paired with a domain.</summary>
    /// <param name="app">The app.</param>
    /// <param name="domain">The domain.</param>
    /// <returns><see langword="true"/> when the app's <c>domain_ids</c> hold the domain.</returns>
    public static bool IsPaired(AppResponse app, DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(domain);
        return (app.DomainIds ?? []).Contains(domain.Id);
    }

    /// <summary>
    /// Runs setup: the first read, the heading, the five steps and the checklist of the second read.
    /// </summary>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns><see cref="ExitCodes.Success"/>.</returns>
    /// <exception cref="CliException">
    /// The key may not read domains, apps or links (exit code <see cref="ExitCodes.Unauthorized"/>), or a
    /// failure stopped a step.
    /// </exception>
    /// <exception cref="KyberwareApiException">A read or a write failed in a way that stops setup.</exception>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        WorkspaceReader reader = new(Api);
        WorkspaceSnapshot start = await reader.ReadAsync(includeHealth: false, cancellationToken);
        EnsureReadable(start);
        _snapshot = start;
        Domains.AddRange(start.Domains.Value ?? []);
        Apps.AddRange(start.Apps.Value ?? []);
        Domain = SetupChecklist.SetupDomain(Domains);

        string workspace = "workspace " + (start.Tenant.Value is { } tenant ? tenant.Name : AuthCommands.NotVisible);
        Output.WriteHeading(Heading, "· " + _profile.Server.Authority + " · " + workspace);
        Output.Info(StepsInfo);
        Output.Info(StopInfo);

        await SetupDomainStep.RunAsync(this, cancellationToken);
        await SetupDnsStep.RunAsync(this, cancellationToken);
        await SetupAppStep.RunAsync(this, cancellationToken);
        await SetupLinkStep.RunAsync(this, cancellationToken);
        await SetupSdkStep.RunAsync(this, cancellationToken);

        WorkspaceSnapshot end = await reader.ReadAsync(includeHealth: false, cancellationToken);
        IReadOnlyList<StatusItem> steps = SetupChecklist.Build(end, Context.LocalTimeZone);
        IReadOnlyList<ChecklistItem> items = StatusItemView.ToChecklist(steps);
        Output.WriteChecklist(ChecklistHeading, SetupChecklist.Progress(steps), items, ChecklistLayout.For(items));
        Output.Info(StatusInfo);
        return ExitCodes.Success;
    }

    /// <summary>Makes a domain the domain the steps work on and puts it into <see cref="Domains"/>.</summary>
    /// <param name="domain">The domain as the server answered.</param>
    public void SetDomain(DomainResponse domain)
    {
        UpdateDomain(domain);
        Domain = domain;
    }

    /// <summary>
    /// Puts a domain as the server answered into <see cref="Domains"/>, replacing the one with its id,
    /// without making it the domain the steps work on.
    /// </summary>
    /// <param name="domain">The domain.</param>
    public void UpdateDomain(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        int index = Domains.FindIndex(candidate => candidate.Id == domain.Id);
        if (index >= 0)
        {
            Domains[index] = domain;
        }
        else
        {
            Domains.Add(domain);
        }
    }

    /// <summary>Puts an app as the server answered into <see cref="Apps"/>, replacing the one with its id.</summary>
    /// <param name="app">The app.</param>
    public void SetApp(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        int index = Apps.FindIndex(candidate => candidate.Id == app.Id);
        if (index >= 0)
        {
            Apps[index] = app;
        }
        else
        {
            Apps.Add(app);
        }
    }

    /// <summary>The apps of a platform, in the order of <see cref="Apps"/>.</summary>
    /// <param name="platform">The platform, <see cref="AppInputs.Ios"/> or <see cref="AppInputs.Android"/>.</param>
    /// <returns>The apps.</returns>
    public List<AppResponse> AppsOf(string platform) => Apps.Where(app => IsPlatform(app, platform)).ToList();

    /// <summary>Writes the line of a step that is already done: <c>✓ &lt;Label&gt;: &lt;checklist text&gt;</c>.</summary>
    /// <param name="item">The checklist item of the step.</param>
    public void WriteDone(StatusItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Output.Success(item.Label + ": " + item.Summary);
    }

    /// <summary>
    /// Writes the error of a refused value, as a failure that stops a command would show it, before the
    /// question is asked again.
    /// </summary>
    /// <param name="exception">The refusal.</param>
    public void WriteRejected(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        WriteError(ProblemTranslator.Translate(exception), exception);
    }

    /// <summary>
    /// Writes the error of a refused value that carries a hint of its own (for example
    /// <see cref="ProblemTranslator.WithHint"/>), before the question is asked again.
    /// </summary>
    /// <param name="exception">The failure; its inner exception is the refusal, if any.</param>
    public void WriteRejected(CliException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        WriteError(new CliError(exception.Message, exception.Hint, exception.ExitCode), exception.InnerException as KyberwareApiException);
    }

    /// <summary>
    /// Asks a question until the answer parses. A parse failure (a <see cref="CliException"/> with exit
    /// code <see cref="ExitCodes.Usage"/>, whose message never repeats a key) is written as a warning.
    /// </summary>
    /// <typeparam name="T">The parsed value.</typeparam>
    /// <param name="question">The question.</param>
    /// <param name="parse">Reads the answer, or throws a <see cref="CliException"/> that says why not.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The parsed value.</returns>
    public async Task<T> AskUntilValidAsync<T>(string question, Func<string, T> parse, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(parse);

        while (true)
        {
            string answer = await Prompt.AskAsync(question, cancellationToken);
            try
            {
                return parse(answer);
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.Usage)
            {
                Output.Warning(ex.Message);
            }
        }
    }

    /// <summary>
    /// Stops setup unless the domains, apps, links and SDK keys were read: a 403 with the
    /// <c>AccessDenied</c> failure of what the key may not read, any other failure with the server's
    /// answer.
    /// </summary>
    /// <param name="snapshot">The first read.</param>
    /// <exception cref="CliException">The key may not read domains, apps or links.</exception>
    /// <exception cref="KyberwareApiException">A read failed for another reason.</exception>
    private static void EnsureReadable(WorkspaceSnapshot snapshot)
    {
        EnsureRead(snapshot.Domains, AccessDenied.ReadDomains);
        EnsureRead(snapshot.Apps, AccessDenied.ReadApps);
        EnsureRead(snapshot.Links, AccessDenied.ReadLinks);
        EnsureRead(snapshot.SdkKey, AccessDenied.ReadApps);
    }

    /// <summary>
    /// Stops setup unless a readout was read: a 403 becomes the forbidden factory's failure; a 404 (a
    /// server that does not offer the data) and every other failure are thrown as the server answered.
    /// </summary>
    /// <typeparam name="T">The data read.</typeparam>
    /// <param name="readout">The readout.</param>
    /// <param name="forbidden">The failure for a 403.</param>
    private static void EnsureRead<T>(Readout<T> readout, Func<Exception?, CliException> forbidden)
    {
        if (readout.IsRead)
        {
            return;
        }

        if (readout.State == ReadoutState.NotVisible && !readout.IsNotReported)
        {
            throw forbidden(readout.Error);
        }

        throw readout.Error ?? new CliException("The Kyberware server answered with an error.");
    }

    /// <summary>Writes an error line with its hint, and with <c>--verbose</c> the request line and the trace id.</summary>
    /// <param name="error">The message, hint and exit code.</param>
    /// <param name="request">The refused request, or <see langword="null"/>.</param>
    private void WriteError(CliError error, KyberwareApiException? request)
    {
        CliError shown = Context.Verbose && request is not null
            ? error with { Message = error.Message + "\n" + CommandRunner.DescribeRequest(request) }
            : error;
        Output.Error(shown, Context.Verbose, request?.Problem?.TraceId);
    }
}
