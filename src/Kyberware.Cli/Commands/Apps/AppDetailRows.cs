using Kyberware.Cli.Apps;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>The label/value rows <c>kyberware apps get</c> shows for an app.</summary>
internal static class AppDetailRows
{
    /// <summary>
    /// The rows of an app: <c>App</c> (its title) and <c>ID</c>; for iOS <c>Team id</c>,
    /// <c>Apple app id</c>, <c>App Store id</c> and <c>App Clip</c>; for Android <c>Fingerprints</c>, the
    /// first fingerprint and every further one in a row of its own with an empty label, and the same for
    /// <c>Play fingerprints</c>, if there are some; then
    /// <c>Store URL</c> (<see cref="AppDisplay.StoreText"/>), <c>Custom scheme</c>, <c>Domains</c> and
    /// <c>Created</c>. Text the server stored goes through <see cref="TerminalText.Reveal"/>.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <param name="domains">The domains of the workspace, for the hosts, or <see langword="null"/> when the key may not read them.</param>
    /// <param name="zone">The time zone the creation time is shown in.</param>
    /// <returns>The rows; a <see langword="null"/> value is shown as <c>-</c>.</returns>
    public static IReadOnlyList<(string Label, string? Value)> For(
        AppResponse app,
        IReadOnlyList<DomainResponse>? domains,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(zone);

        List<(string Label, string? Value)> rows =
        [
            ("App", AppDisplay.Title(app)),
            ("ID", AppColumns.Id(app)),
        ];

        if (AppColumns.IsIos(app))
        {
            rows.Add(("Team id", Shown(app.TeamId)));
            rows.Add(("Apple app id", Shown(AppDisplay.AppleAppId(app))));
            rows.Add(("App Store id", Shown(app.StoreId)));
            rows.Add(("App Clip", Shown(app.AppClipBundleId)));
        }
        else if (AppColumns.IsAndroid(app))
        {
            IReadOnlyList<string> fingerprints = AppColumns.Fingerprints(app);
            rows.Add(("Fingerprints", fingerprints.Count == 0 ? null : Shown(fingerprints[0])));
            rows.AddRange(fingerprints.Skip(1).Select(fingerprint => (string.Empty, Shown(fingerprint))));
            rows.AddRange((app.PlaySigningFingerprints ?? []).Select(
                (fingerprint, i) => (i == 0 ? "Play fingerprints" : string.Empty, Shown(fingerprint))));
        }

        rows.Add(("Store URL", TerminalText.Reveal(AppDisplay.StoreText(app))));
        rows.Add(("Custom scheme", Shown(app.CustomScheme)));
        rows.Add(("Domains", AppColumns.DomainsText(app, domains)));
        rows.Add(("Created", DisplayFormat.Timestamp(app.CreatedAt, zone)));
        return rows;
    }

    /// <summary>A stored value for a row: trimmed and revealed, or <see langword="null"/> (shown as <c>-</c>) when it is blank.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    private static string? Shown(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : TerminalText.Reveal(value.Trim());
}
