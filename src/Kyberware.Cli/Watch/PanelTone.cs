namespace Kyberware.Cli.Watch;

/// <summary>
/// How a piece of the panel is drawn (<see cref="PanelScreen"/>). With colors off every tone is plain, so no SGR
/// sequence is written at all.
/// </summary>
internal enum PanelTone
{
    /// <summary>The terminal's default: labels, values, event names, codes, notice and row texts.</summary>
    Plain,

    /// <summary>Bold: the title text and <c>Recent deliveries</c>.</summary>
    Bold,

    /// <summary>Dim: the box border, subtitle, footer, server, times, details, <c>-</c>, zero segments, notes, <c>·</c> marks and stale numbers.</summary>
    Dim,

    /// <summary>Green, for <c>✓</c>.</summary>
    Ok,

    /// <summary>Yellow, for <c>!</c>.</summary>
    Attention,

    /// <summary>Red, for <c>✗</c>.</summary>
    Failed,

    /// <summary>Teal (the design's cyan): the sparklines of clicks and conversions.</summary>
    Clicks,

    /// <summary>Purple (the design's magenta): the sparklines of installs and attributed installs.</summary>
    Installs,
}
