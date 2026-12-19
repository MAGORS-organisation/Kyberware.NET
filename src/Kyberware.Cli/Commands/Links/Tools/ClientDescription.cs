using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// The one-line description of the client a simulation describes, for the <c>Client</c> row of
/// <c>kyberware links test</c>, for example <c>iOS · iOS 18.0 · Instagram in-app · SK · sk</c>.
/// </summary>
internal static class ClientDescription
{
    /// <summary>The separator between two parts of the line.</summary>
    public const string Separator = " · ";

    /// <summary>Describes a client.</summary>
    /// <param name="request">The simulation request.</param>
    /// <param name="zone">The zone <c>--at</c> is shown in.</param>
    /// <returns>
    /// The platform (<c>iOS</c>, <c>Android</c>, <c>desktop</c>, <c>other</c>, <c>unknown platform</c>,
    /// or <c>platform from the user agent</c> when only a user agent was given), then whatever the
    /// request names: the operating system version, the channel, the country, the language, the
    /// region, <c>app &lt;version&gt;</c>, <c>at &lt;local time&gt;</c> and <c>click id &lt;id&gt;</c>.
    /// </returns>
    public static string Describe(SimulateRequest request, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(zone);

        string? platform = string.IsNullOrWhiteSpace(request.Platform) ? null : ClientVocabulary.PlatformName(request.Platform);
        List<string> parts = [DescribePlatform(platform, request)];

        if (!string.IsNullOrWhiteSpace(request.OsVersion))
        {
            string version = request.OsVersion.Trim();
            parts.Add(platform switch
            {
                "ios" => "iOS " + version,
                "android" => "Android " + version,
                _ => "OS " + version,
            });
        }

        if (!string.IsNullOrWhiteSpace(request.Channel))
        {
            parts.Add(ClientVocabulary.ChannelDisplay(request.Channel) ?? request.Channel.Trim());
        }

        AddIfPresent(parts, null, request.Country);
        AddIfPresent(parts, null, request.Language);
        AddIfPresent(parts, null, request.Region);
        AddIfPresent(parts, "app ", request.AppVersion);

        if (request.At is DateTimeOffset at)
        {
            parts.Add("at " + DisplayFormat.Timestamp(at, zone));
        }

        AddIfPresent(parts, "click id ", request.ClickId);
        return string.Join(Separator, parts);
    }

    /// <summary>The words for the platform of a request.</summary>
    /// <param name="platform">The canonical platform name, or <see langword="null"/> when none was given or it is not known.</param>
    /// <param name="request">The request, for its user agent.</param>
    /// <returns>The platform part of the line.</returns>
    private static string DescribePlatform(string? platform, SimulateRequest request) => platform switch
    {
        "ios" => "iOS",
        "android" => "Android",
        "desktop" => "desktop",
        "other" => "other",
        null when string.IsNullOrWhiteSpace(request.Platform) && !string.IsNullOrWhiteSpace(request.UserAgent) =>
            "platform from the user agent",
        _ => "unknown platform",
    };

    /// <summary>Adds a part when the value is not blank.</summary>
    /// <param name="parts">The parts of the line.</param>
    /// <param name="prefix">The words before the value, or <see langword="null"/>.</param>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    private static void AddIfPresent(List<string> parts, string? prefix, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parts.Add(prefix + value.Trim());
        }
    }
}
