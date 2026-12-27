using System.Globalization;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Webhooks;

namespace Kyberware.Cli.Watch;

/// <summary>
/// Every fixed text of <c>kyberware watch</c>: the refusals and failures (U1 to U3, E1 to E9), the Info line of
/// <c>--stop-after</c> (I1), the words of the panel and the notice reasons, and the builders of the texts with
/// values in them. The row texts that <c>kyberware status</c> shows too come from <c>HealthChecks</c> and
/// <c>StatusItemWording</c>, the filter text from <see cref="AnalyticsFilter.Describe"/>.
/// </summary>
/// <remarks>
/// A command named in an error hint is wrapped in backticks; notices, rows and the footer name no command.
/// </remarks>
internal static class WatchTexts
{
    /// <summary>U1: the table format, and standard output is not a terminal.</summary>
    public const string OutputNotTerminal = "`kyberware watch` draws a live panel, and standard output is not a terminal.";

    /// <summary>The hint of <see cref="OutputNotTerminal"/>.</summary>
    public const string OutputNotTerminalHint = "For a feed that scripts can read, run `kyberware watch --json`.";

    /// <summary>U3: the table format, standard output is a terminal and standard input is not.</summary>
    public const string InputNotTerminal = "`kyberware watch` draws a live panel, and standard input is not a terminal.";

    /// <summary>The hint of <see cref="InputNotTerminal"/>.</summary>
    public const string InputNotTerminalHint =
        "Run it with standard input from the terminal, or run `kyberware watch --json` for a feed that scripts can read.";

    /// <summary>U2a: the terminal cannot move the cursor (<c>TERM=dumb</c>, or Windows reports no virtual terminal).</summary>
    public const string NoCursorMovement = "This terminal cannot draw the live panel: it does not support cursor movement.";

    /// <summary>The hint of <see cref="NoCursorMovement"/>.</summary>
    public const string NoCursorMovementHint = "Use another terminal, or run `kyberware watch --json` for a feed of lines.";

    /// <summary>U2b: not Windows, and <c>TERM</c> is not set.</summary>
    public const string TermNotSet = "This terminal cannot draw the live panel: TERM is not set, so the terminal type is not known.";

    /// <summary>The hint of <see cref="TermNotSet"/>.</summary>
    public const string TermNotSetHint =
        "Set TERM to the type of your terminal, for example xterm-256color, or run `kyberware watch --json` for a feed of lines.";

    /// <summary>E1: the stream answered 404.</summary>
    public const string NoStream = "This server has no live statistics stream.";

    /// <summary>The hint of <see cref="NoStream"/>.</summary>
    public const string NoStreamHint = "Use `kyberware stats summary` for the numbers of a period, or update the Kyberware server.";

    /// <summary>The hint of E3 (<see cref="ClockAhead"/>).</summary>
    public const string ClockAheadHint = "Set this computer's clock right, or give a longer --last.";

    /// <summary>E4: too many streams are open for the workspace; also the reason of its notice.</summary>
    public const string TooManyStreams = "Too many live statistics streams are open for this workspace.";

    /// <summary>The hint of <see cref="TooManyStreams"/>.</summary>
    public const string TooManyStreamsHint =
        "Close another `kyberware watch` or a dashboard with live numbers, then run the command again.";

    /// <summary>What E5 says instead of a media type when the answer declared none.</summary>
    public const string NoContentType = "no content type";

    /// <summary>E6: a snapshot that is not the expected JSON, or an event over the size limit.</summary>
    public const string Unreadable = "The server sent live statistics that this version of the Kyberware CLI cannot read.";

    /// <summary>The cause of E7 when the body ended cleanly before the first snapshot.</summary>
    public const string ServerClosedIt = "the server closed it";

    /// <summary>The cause of E7 when the body broke off before the first snapshot.</summary>
    public const string ItBrokeOff = "it broke off";

    /// <summary>The hint of E7 (<see cref="FirstNumbersMissing"/>).</summary>
    public const string FirstNumbersMissingHint = "Run the command again; `kyberware status` checks the server and the workspace.";

    /// <summary>The hint of E9 (<see cref="TerminalWriteFailed"/>).</summary>
    public const string TerminalWriteFailedHint = "Run the command again in a terminal.";

    /// <summary>What the feed is called in E8 (<see cref="LocalFiles.StandardOutputFailed"/>).</summary>
    public const string FeedThing = "feed";

    /// <summary>The notice reason of a rate limit other than too many streams.</summary>
    public const string RateLimitReason = "The server's rate limit was reached.";

    /// <summary>The notice reason of a body that broke off.</summary>
    public const string BrokeOffReason = "The live stream broke off.";

    /// <summary>The notice reason of a clean end that is not the routine one.</summary>
    public const string ClosedReason = "The server closed the live stream.";

    /// <summary>The text of a row whose data was not read yet.</summary>
    public const string Reading = "reading";

    /// <summary>The label of the clicks.</summary>
    public const string ClicksLabel = "Clicks";

    /// <summary>The label of the installs.</summary>
    public const string InstallsLabel = "Installs";

    /// <summary>The label of the attributed installs.</summary>
    public const string AttributedLabel = "Attributed";

    /// <summary>The label of the conversions.</summary>
    public const string ConversionsLabel = "Conversions";

    /// <summary>The word of delivered deliveries.</summary>
    public const string Delivered = "delivered";

    /// <summary>The word of deliveries that failed and will be retried.</summary>
    public const string Retrying = "retrying";

    /// <summary>The word of deliveries that wait for their first attempt.</summary>
    public const string Waiting = "waiting";

    /// <summary>The word of deliveries with the status <c>failed</c>.</summary>
    public const string Failed = "failed";

    /// <summary>The word of deliveries that were given up.</summary>
    public const string GivenUp = "given up";

    /// <summary>The note of the webhooks row when as many deliveries were read as the session asks for.</summary>
    public static readonly string NewestNote =
        string.Create(CultureInfo.InvariantCulture, $"of the newest {WebhookApi.NewestDeliveries}");

    /// <summary>The heading of the delivery lines.</summary>
    public const string RecentDeliveries = "Recent deliveries";

    /// <summary>The line of the delivery section when there are no deliveries.</summary>
    public const string NoneYet = "none yet";

    /// <summary>What the detail of a retrying delivery says before the time of its next attempt.</summary>
    public const string NextTryPrefix = "retrying, next try ";

    /// <summary>The footer while paused.</summary>
    public const string PausedFooter = "q quit · p resume · paused";

    /// <summary>What the time on the top line starts with while paused.</summary>
    public const string Paused = "paused";

    /// <summary>The first line the screen shows when the window is too small for the panel.</summary>
    public const string SmallWindow = "Make the window larger to see the live panel: at least 61 columns and 13 rows.";

    /// <summary>The second line the screen shows when the window is too small for the panel.</summary>
    public const string PressQ = "Press q to quit.";

    /// <summary>The format of a local time on the panel.</summary>
    private const string TimeFormat = "HH:mm:ss";

    /// <summary>What separates the parts of the subtitle and the title.</summary>
    private const string Separator = " · ";

    /// <summary>E3: the server refused the window because the local clock is ahead by more than it.</summary>
    /// <param name="window">The moving window.</param>
    /// <returns>For example <c>This computer's clock is ahead of the server's by more than 1 minute, so the server refused the window.</c></returns>
    public static string ClockAhead(TimeSpan window) =>
        "This computer's clock is ahead of the server's by more than " + DurationArgument.Format(window)
            + ", so the server refused the window.";

    /// <summary>E5: a 2xx answer that is not an event stream.</summary>
    /// <param name="mediaType">The media type without parameters, or <see langword="null"/> for none.</param>
    /// <returns>For example <c>The server answered the live statistics request with text/html, not with an event stream.</c></returns>
    public static string NotEventStream(string? mediaType) =>
        "The server answered the live statistics request with "
            + (string.IsNullOrWhiteSpace(mediaType) ? NoContentType : TerminalText.Reveal(mediaType.Trim()))
            + ", not with an event stream.";

    /// <summary>E7: the first connection ended before its first snapshot.</summary>
    /// <param name="cause">How: <see cref="ServerClosedIt"/>, <see cref="ItBrokeOff"/> or <see cref="NothingArrived"/>.</param>
    /// <returns>The message.</returns>
    public static string FirstNumbersMissing(string cause) =>
        "The live statistics stream ended before the first numbers arrived: " + cause + ".";

    /// <summary>The cause of E7 when no event arrived within the idle limit.</summary>
    /// <param name="idleLimit">The idle limit.</param>
    /// <returns>For example <c>nothing arrived for 30 seconds</c>.</returns>
    public static string NothingArrived(TimeSpan idleLimit) =>
        string.Create(CultureInfo.InvariantCulture, $"nothing arrived for {Seconds(idleLimit)} seconds");

    /// <summary>E9: writing the panel to the terminal failed.</summary>
    /// <param name="cause">The failure.</param>
    /// <returns>For example <c>Cannot write to the terminal: Broken pipe.</c></returns>
    public static string TerminalWriteFailed(IOException cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        return "Cannot write to the terminal: " + TerminalText.Sanitize(cause.Message.Trim()).TrimEnd('.') + ".";
    }

    /// <summary>I1: the time of <c>--stop-after</c> was reached.</summary>
    /// <param name="stopAfter">The duration of <c>--stop-after</c>.</param>
    /// <returns>For example <c>Stopped after 10 minutes, as --stop-after asked.</c></returns>
    public static string StoppedAfter(TimeSpan stopAfter) =>
        "Stopped after " + DurationArgument.Format(stopAfter) + ", as --stop-after asked.";

    /// <summary>The notice reason of an answer with HTTP 408 or 5xx.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <returns>For example <c>The server answered HTTP 503.</c></returns>
    public static string ServerAnswered(int status) =>
        string.Create(CultureInfo.InvariantCulture, $"The server answered HTTP {status}.");

    /// <summary>The notice reason of a connection that stayed silent for the idle limit.</summary>
    /// <param name="idleLimit">The idle limit.</param>
    /// <returns>For example <c>No news from the server for 30 seconds.</c></returns>
    public static string Stalled(TimeSpan idleLimit) =>
        string.Create(CultureInfo.InvariantCulture, $"No news from the server for {Seconds(idleLimit)} seconds.");

    /// <summary>The notice of a failure of the stream: the reason and when the session connects again.</summary>
    /// <param name="reason">The reason, a sentence.</param>
    /// <param name="due">When the next connection starts.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>For example <c>The server answered HTTP 503. Trying again at 21:14:09.</c></returns>
    public static string TryAgain(string reason, DateTimeOffset due, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return reason + " Trying again at " + LocalTime(due, zone) + ".";
    }

    /// <summary>
    /// The subtitle of the panel: <c>Last</c>, the window and the filters of the four totals
    /// (<see cref="AnalyticsFilter.Describe"/>), every character made visible.
    /// </summary>
    /// <param name="window">The moving window.</param>
    /// <param name="filter">The filters.</param>
    /// <returns>For example <c>Last 15 minutes · link go.example.com/autumn · bots excluded</c>.</returns>
    public static string Subtitle(TimeSpan window, AnalyticsFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        string filters = filter.Describe(FilterReach.Totals);
        string text = "Last " + WindowPhrase(window) + (filters.Length == 0 ? string.Empty : Separator + filters);
        return TerminalText.Reveal(text);
    }

    /// <summary>A window in words without a leading <c>1 </c>: <c>minute</c>, <c>15 minutes</c>, <c>hour</c>, <c>24 hours</c>, <c>90 seconds</c>.</summary>
    /// <param name="window">The moving window.</param>
    /// <returns>The phrase.</returns>
    public static string WindowPhrase(TimeSpan window)
    {
        string words = DurationArgument.Format(window);
        return words.StartsWith("1 ", StringComparison.Ordinal) ? words[2..] : words;
    }

    /// <summary>The title of the panel: the CLI version and, when it is known, the workspace.</summary>
    /// <param name="workspaceName">The workspace's name, or <see langword="null"/> when it is not visible.</param>
    /// <returns>For example <c>Kyberware CLI 1.0.0-a1 · workspace Default</c>.</returns>
    public static string Title(string? workspaceName)
    {
        string title = "Kyberware CLI " + CliApplication.ProductVersion;
        return workspaceName is null ? title : title + Separator + "workspace " + TerminalText.Reveal(workspaceName);
    }

    /// <summary>The footer of the panel while it is live.</summary>
    /// <param name="interval">The interval of the server's polls.</param>
    /// <returns>For example <c>q quit · p pause · every 5 s</c>.</returns>
    public static string Footer(TimeSpan interval) =>
        string.Create(CultureInfo.InvariantCulture, $"q quit · p pause · every {Seconds(interval)} s");

    /// <summary>A local time on the panel, <c>HH:mm:ss</c>.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>For example <c>21:14:05</c>.</returns>
    public static string LocalTime(DateTimeOffset instant, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return TimeZoneInfo.ConvertTime(instant, zone).ToString(TimeFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>A whole number of seconds, rounded up.</summary>
    /// <param name="value">The duration.</param>
    /// <returns>The seconds.</returns>
    private static long Seconds(TimeSpan value) => (long)Math.Ceiling(value.TotalSeconds);
}
