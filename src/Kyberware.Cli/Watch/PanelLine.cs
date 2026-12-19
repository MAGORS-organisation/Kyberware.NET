namespace Kyberware.Cli.Watch;

/// <summary>One line of the panel as <see cref="WatchPanel.Render"/> lays it out: its pieces from left to right.</summary>
/// <param name="Segments">The pieces; together exactly as wide as the line.</param>
internal sealed record PanelLine(IReadOnlyList<PanelSegment> Segments)
{
    /// <summary>The text of the line without its tones.</summary>
    public string Text => string.Concat(Segments.Select(segment => segment.Text));
}
