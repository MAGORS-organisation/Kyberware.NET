using System.CommandLine;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Watch;

/// <summary>
/// The options of <c>kyberware watch</c>: <c>--last</c>, <c>--interval</c> and <c>--stop-after</c>, then the
/// analytics filters (<see cref="AnalyticsOptions"/> without a period, because the window always ends now).
/// </summary>
/// <remarks>
/// The three durations are text options read in the action, so their messages are those of
/// <see cref="DurationArgument"/>, with examples inside each option's range. <c>--last</c> carries the name of
/// the <c>stats</c> option for the length of a period that ends now, with its own range and help. No completion
/// values are attached: the durations are free, and the platforms belong to <see cref="AnalyticsOptions"/>.
/// </remarks>
internal sealed class WatchOptions
{
    /// <summary>The window when <c>--last</c> is not given: 1 minute.</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(1);

    /// <summary>The shortest <c>--last</c>: 1 minute.</summary>
    public static readonly TimeSpan MinWindow = TimeSpan.FromMinutes(1);

    /// <summary>The longest <c>--last</c>: 24 hours.</summary>
    public static readonly TimeSpan MaxWindow = TimeSpan.FromHours(24);

    /// <summary>The interval when <c>--interval</c> is not given: 5 seconds.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);

    /// <summary>The shortest <c>--interval</c>: 2 seconds, the server's minimum.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);

    /// <summary>The longest <c>--interval</c>: 60 seconds, the server's maximum.</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromSeconds(60);

    /// <summary>The shortest <c>--stop-after</c>: 10 seconds.</summary>
    public static readonly TimeSpan MinStopAfter = TimeSpan.FromSeconds(10);

    /// <summary>The longest <c>--stop-after</c>: 30 days.</summary>
    public static readonly TimeSpan MaxStopAfter = TimeSpan.FromDays(30);

    /// <summary>The help text of <c>--last</c>.</summary>
    internal const string LastDescription = "Length of the moving period the numbers count, from 1m to 24h. Default: 1m.";

    /// <summary>The help text of <c>--interval</c>.</summary>
    internal const string IntervalDescription = "How often the server counts again, from 2s to 60s. Default: 5s.";

    /// <summary>The help text of <c>--stop-after</c>.</summary>
    internal const string StopAfterDescription =
        "Stop by itself after this long, from 10s to 30d. Default: run until you press q or Ctrl+C.";

    /// <summary>The help text of <c>--country</c>: the panel and the feed have the totals (<see cref="FilterReach.Totals"/>).</summary>
    internal const string CountryDescription =
        "Count only the clicks from this country, for example SK. This does not change the installs and the conversions.";

    /// <summary>The help text of <c>--platform</c>.</summary>
    internal const string PlatformDescription =
        "Count only this platform: ios, android, desktop, other, bot or unknown. "
        + "The browser decides for the clicks, and the app for the installs and the conversions.";

    /// <summary>Creates the options.</summary>
    public WatchOptions()
    {
        Last = Duration("--last", LastDescription);
        Interval = Duration("--interval", IntervalDescription);
        StopAfter = Duration("--stop-after", StopAfterDescription);
        Analytics = new AnalyticsOptions(window: false, filters: true);
        Analytics.Country.Description = CountryDescription;
        Analytics.Platform.Description = PlatformDescription;
    }

    /// <summary><c>--last &lt;duration&gt;</c>: the length of the moving window.</summary>
    public Option<string?> Last { get; }

    /// <summary><c>--interval &lt;duration&gt;</c>: how often the server counts again.</summary>
    public Option<string?> Interval { get; }

    /// <summary><c>--stop-after &lt;duration&gt;</c>: when the command stops by itself.</summary>
    public Option<string?> StopAfter { get; }

    /// <summary>The analytics filters: <c>--link</c>, <c>--domain</c>, <c>--template</c>, <c>--country</c>, <c>--platform</c>, <c>--include-bots</c>.</summary>
    public AnalyticsOptions Analytics { get; }

    /// <summary>Adds the options to the command in the order of the help: the three durations, then the filters.</summary>
    /// <param name="command">The <c>watch</c> command.</param>
    public void AddTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Options.Add(Last);
        command.Options.Add(Interval);
        command.Options.Add(StopAfter);
        Analytics.AddTo(command);
    }

    /// <summary>
    /// Reads the three durations, without any request, in the order <c>--last</c>, <c>--interval</c>,
    /// <c>--stop-after</c>; the first failure is reported.
    /// </summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns>The durations, with the defaults where an option is not given.</returns>
    /// <exception cref="CliException">
    /// A value is not a duration or outside its option's range (the texts of <see cref="DurationArgument"/>, exit
    /// code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public WatchChoices Read(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);

        string? last = parse.GetValue(Last);
        string? interval = parse.GetValue(Interval);
        string? stopAfter = parse.GetValue(StopAfter);

        TimeSpan window = last is null
            ? DefaultWindow
            : DurationArgument.Parse(last, "--last", MinWindow, MaxWindow, "15m or 1h");
        TimeSpan every = interval is null
            ? DefaultInterval
            : DurationArgument.Parse(interval, "--interval", MinInterval, MaxInterval, "5s or 30s");
        TimeSpan? stop = stopAfter is null
            ? null
            : DurationArgument.Parse(stopAfter, "--stop-after", MinStopAfter, MaxStopAfter, "30m or 8h");

        return new WatchChoices(window, every, stop);
    }

    /// <summary>A duration option with one value, named <c>duration</c> in help.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<string?> Duration(string name, string description) =>
        new(name)
        {
            Description = description,
            HelpName = "duration",
            Arity = ArgumentArity.ExactlyOne,
        };
}
