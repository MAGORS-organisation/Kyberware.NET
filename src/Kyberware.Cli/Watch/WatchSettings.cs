using Kyberware.Cli.Analytics;
using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Watch;

/// <summary>Everything a session of <c>kyberware watch</c> runs with, fixed when it starts.</summary>
/// <param name="Window">The moving window the numbers count.</param>
/// <param name="Interval">How often the server counts again.</param>
/// <param name="StopAfter">When the session stops by itself, measured from its start, or <see langword="null"/>.</param>
/// <param name="Filter">The filters after the lookups.</param>
/// <param name="Subtitle">The subtitle of the panel (<see cref="WatchTexts.Subtitle"/>).</param>
/// <param name="WorkspaceName">The workspace's name for the title; <see langword="null"/> when it is not visible, and in the feed.</param>
/// <param name="ServerName">The server on the bottom line: the authority of the profile's server address.</param>
/// <param name="CredentialKind">The credential of the session, which words the rows a credential may not read.</param>
/// <param name="ReadKeys">
/// Whether keys are read: in the panel when keys can be read at all, in the feed only when standard output is a
/// terminal too.
/// </param>
/// <param name="Panel">Whether the session draws the panel; <see langword="false"/> for the feed.</param>
internal sealed record WatchSettings(
    TimeSpan Window,
    TimeSpan Interval,
    TimeSpan? StopAfter,
    AnalyticsFilter Filter,
    string Subtitle,
    string? WorkspaceName,
    string ServerName,
    CredentialKind CredentialKind,
    bool ReadKeys,
    bool Panel)
{
    /// <summary>How long a connection may stay silent before it counts as dead (<see cref="ReconnectPolicy.IdleLimit"/>).</summary>
    public TimeSpan IdleLimit => ReconnectPolicy.IdleLimit(Interval);
}
