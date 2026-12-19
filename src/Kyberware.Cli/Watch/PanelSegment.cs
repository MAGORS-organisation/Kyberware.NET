namespace Kyberware.Cli.Watch;

/// <summary>A piece of text on one line of the panel, drawn in one tone.</summary>
/// <param name="Text">The text; never holds a control character.</param>
/// <param name="Tone">How it is drawn.</param>
/// <param name="Optional">
/// Whether the piece belongs to a part of a row that is left out when the row would not fit (<see cref="RowView"/>).
/// </param>
internal readonly record struct PanelSegment(string Text, PanelTone Tone, bool Optional = false);
