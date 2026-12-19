using System.CommandLine;
using System.Text;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Watch;
using Kyberware.Domain.Contracts;

using Spectre.Console;

namespace Kyberware.Cli.Commands.Watch;

/// <summary>
/// <c>kyberware watch</c>: four live counts of a moving window from <c>GET /api/v1/analytics/stream</c>, with the
/// webhook deliveries, abuse reports and domains read in the background; a panel in a terminal, a feed of records in
/// JSON, YAML or CSV.
/// </summary>
/// <remarks>
/// <para>
/// The order of the checks: the options and the filters (exit 2, no profile, no request); the mode (the table format
/// needs a terminal on standard output and standard input that can move the cursor, else exit 2 naming the feed); the
/// profile; the diagnostics route, inside which the API client is built; the <c>--link</c> and <c>--template</c>
/// lookups; for the panel the workspace's name; the first connection with its clock calibration and its first
/// snapshot. Every failure up to there ends the command the normal way, before the panel opens.
/// </para>
/// <para>
/// From the first snapshot on <see cref="WatchSession"/> runs: it reconnects with backoff, and only a refused
/// credential or permission, a missing route, a refused request, a redirect or a sign-in that cannot be renewed end
/// it. q, Q and Escape end it with exit 0; <c>--stop-after</c> with exit 0 and an information line; Ctrl+C with 130.
/// The command only reads, so it sends no <c>Idempotency-Key</c>.
/// </para>
/// </remarks>
internal static class WatchCommand
{
    /// <summary>How often the start looks at the clock while it waits for the first snapshot.</summary>
    private static readonly TimeSpan FirstSnapshotPoll = TimeSpan.FromMilliseconds(100);

    /// <summary>The encoding of a feed into a pipe or a file: UTF-8 without a byte order mark, as the console writes.</summary>
    private static readonly UTF8Encoding FeedEncoding = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Sets the options and the action of <c>kyberware watch</c>.</summary>
    /// <param name="command">The <c>watch</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    public static void Configure(Command command, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(services);

        WatchOptions options = new();
        options.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, options, token), cancellationToken);
        });
    }

    /// <summary>Runs the command: the checks and the start, then the session.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="options">The options of the command.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C or SIGTERM.</param>
    /// <returns>0 after q, Q, Escape or <c>--stop-after</c>.</returns>
    /// <exception cref="CliException">A usage error, a failure of the start, or a failure that ended the session.</exception>
    /// <exception cref="KyberwareApiException">A refusal of the server that the translator words.</exception>
    internal static async Task<int> RunAsync(CliContext context, WatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);

        // 1. Everything that needs no server, before the profile is read.
        WatchChoices choices = options.Read(context.Parse);
        AnalyticsFilterInput input = options.Analytics.ReadFilterInput(context.Parse);

        // 2. The mode: the feed in a machine format, else the panel, which needs a terminal that can draw it.
        bool panel = context.Output.Format == OutputFormat.Table;
        PanelScreen? screen = panel ? CheckTerminal(context) : null;

        // 3. The profile.
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);

        // 4. The client's diagnostics go to the log until the command ends; the log holds them while the panel is open.
        WatchLog log = new(context.WriteVerbose, context.Output.Info);
        using IDisposable route = context.RouteDiagnostics(new DiagnosticRoute(log.Verbose, log.Notice));
        KyberwareApiClient api = context.CreateApiClient(profile);

        // 5. The lookups of --link and --template.
        AnalyticsFilter filter = await options.Analytics.ResolveFilterAsync(input, api, cancellationToken);

        // 6. The workspace's name for the title of the panel.
        string? workspace = panel ? await ReadWorkspaceNameAsync(api, cancellationToken) : null;

        WatchSettings settings = new(
            choices.Window,
            choices.Interval,
            choices.StopAfter,
            filter,
            WatchTexts.Subtitle(choices.Window, filter),
            workspace,
            profile.Server.Authority,
            context.CredentialKind,
            ReadKeys: context.KeyInput.IsAvailable && (panel || !context.Environment.IsOutputRedirected),
            panel);

        // 7. The first connection and its first snapshot.
        OpenedStream first = await OpenFirstAsync(api, settings, context.Clock, cancellationToken);
        StreamEvent snapshot;
        DateTimeOffset at;
        try
        {
            (snapshot, at) = await FirstSnapshotAsync(context, first.Connection, settings.IdleLimit, cancellationToken);
        }
        catch
        {
            await first.Connection.DisposeAsync();
            throw;
        }

        // 8. The session, which owns the connection now. A feed into a pipe or a file goes through standard output's
        // byte stream, which reports a reader that went away (E8); the console writer would count every write as done.
        // Disposing the writer after a failed write cannot fail again: a failed write leaves nothing buffered.
        await using StreamWriter? redirectedFeed = screen is null && context.Environment.IsOutputRedirected
            ? new StreamWriter(context.OpenStandardOutput(), FeedEncoding)
            : null;
        IWatchSink sink = screen is not null
            ? new PanelSink(screen, context.Stdout, context.LocalTimeZone, context.Clock, new PosixTerminalSignals(), context.Charts)
            : new FeedSink(
                new WatchFeed(
                    redirectedFeed ?? context.Stdout.Profile.Out.Writer,
                    context.Output.Format,
                    terminalCsv: !context.Environment.IsOutputRedirected),
                context.Output);
        WatchSession session = new(
            settings,
            api,
            context.Clock,
            context.Delay,
            context.KeyInput,
            sink,
            log,
            writeVerboseEachTick: !panel || context.Environment.IsErrorRedirected,
            context.WriteVerbose);
        WatchEnd end = await session.RunAsync(first, snapshot, at, cancellationToken);

        if (end == WatchEnd.StopAfter && choices.StopAfter is TimeSpan stopAfter)
        {
            context.Output.Info(WatchTexts.StoppedAfter(stopAfter));
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The checks of the panel: standard output and standard input are terminals, and the terminal can move the
    /// cursor (<see cref="PanelScreen.CanDraw"/>). Nothing is written and nothing is read from the server.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <returns>The screen the panel is drawn on.</returns>
    /// <exception cref="CliException">U1, U3, U2a or U2b (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static PanelScreen CheckTerminal(CliContext context)
    {
        if (context.Environment.IsOutputRedirected)
        {
            throw new CliException(WatchTexts.OutputNotTerminal, ExitCodes.Usage, WatchTexts.OutputNotTerminalHint);
        }

        if (context.Environment.IsInputRedirected)
        {
            throw new CliException(WatchTexts.InputNotTerminal, ExitCodes.Usage, WatchTexts.InputNotTerminalHint);
        }

        bool colors = context.Stdout.Profile.Capabilities.ColorSystem != ColorSystem.NoColors;
        PanelScreen screen = PanelScreen.Create(context.Stdout.Profile.Out.Writer, colors, context.Environment);
        if (screen.CanDraw)
        {
            return screen;
        }

        throw screen.TermMissing
            ? new CliException(WatchTexts.TermNotSet, ExitCodes.Usage, WatchTexts.TermNotSetHint)
            : new CliException(WatchTexts.NoCursorMovement, ExitCodes.Usage, WatchTexts.NoCursorMovementHint);
    }

    /// <summary>
    /// Reads the workspace's name for the title of the panel. A key or role that may not read the workspace (403), or a
    /// server that does not report it (404), leaves the title without it; a 401 and every other failure end the
    /// command, as for <c>kyberware status</c>.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The name, or <see langword="null"/> when it is not visible.</returns>
    private static async Task<string?> ReadWorkspaceNameAsync(KyberwareApiClient api, CancellationToken cancellationToken)
    {
        try
        {
            TenantResponse tenant = await api.GetAsync<TenantResponse>(
                AuthCommands.TenantPath,
                null,
                cancellationToken,
                retryOnRateLimit: true);
            return string.IsNullOrWhiteSpace(tenant.Name) ? null : tenant.Name;
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 403 or 404)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens the first connection of the stream, calibrated to the server's clock; a refusal becomes what the command
    /// ends with (<see cref="StreamErrors.Fatal"/>: E1, E3, E4, <see cref="AccessDenied.ReadAnalytics"/>, or the
    /// translator's words).
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="settings">The settings of the session.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="cancellationToken">Cancels the request and the reading of the connection.</param>
    /// <returns>The connection.</returns>
    /// <exception cref="CliException">No answer, a redirect, the token source failed, E5, or a worded refusal.</exception>
    /// <exception cref="KyberwareApiException">A refusal the translator words.</exception>
    private static async Task<OpenedStream> OpenFirstAsync(
        KyberwareApiClient api,
        WatchSettings settings,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        try
        {
            return await StreamOpener.OpenAsync(api, settings, clock, TimeSpan.Zero, number: 1, cancellationToken);
        }
        catch (KyberwareApiException ex)
        {
            Exception fatal = StreamErrors.Fatal(ex, settings.Window);
            if (ReferenceEquals(fatal, ex))
            {
                throw;
            }

            throw fatal;
        }
    }

    /// <summary>
    /// Waits for the first snapshot of the first connection, looking at the clock every 100 milliseconds against the
    /// idle limit; heartbeats and other events before it are skipped, but count as signs of life.
    /// </summary>
    /// <param name="context">The context, for the clock and the waits.</param>
    /// <param name="connection">The first connection.</param>
    /// <param name="idleLimit">How long the connection may stay silent.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The snapshot and when it arrived.</returns>
    /// <exception cref="CliException">
    /// E7 when the body ended, broke off or stayed silent before the first snapshot; E6 when an event cannot be read.
    /// </exception>
    private static async Task<(StreamEvent Snapshot, DateTimeOffset At)> FirstSnapshotAsync(
        CliContext context,
        StreamConnection connection,
        TimeSpan idleLimit,
        CancellationToken cancellationToken)
    {
        DateTimeOffset lastSignOfLife = connection.OpenedAt;
        while (true)
        {
            Task<StreamEvent?> next = connection.NextAsync().AsTask();
            while (!next.IsCompleted)
            {
                if (context.Clock.GetUtcNow() - lastSignOfLife >= idleLimit)
                {
                    connection.Abandon();
                    await ((Task)next).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    throw StreamErrors.FirstNumbersMissing(WatchTexts.NothingArrived(idleLimit), null);
                }

                await context.Delay(FirstSnapshotPoll, cancellationToken);
            }

            StreamEvent? item;
            try
            {
                item = await next;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                throw StreamErrors.FirstNumbersMissing(WatchTexts.ItBrokeOff, ex);
            }

            DateTimeOffset at = context.Clock.GetUtcNow();
            if (item is not { } streamEvent)
            {
                throw StreamErrors.FirstNumbersMissing(WatchTexts.ServerClosedIt, null);
            }

            if (streamEvent.Kind == StreamEventKind.Snapshot)
            {
                return (streamEvent, at);
            }

            lastSignOfLife = at;
        }
    }
}
