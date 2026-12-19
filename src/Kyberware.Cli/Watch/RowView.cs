namespace Kyberware.Cli.Watch;

/// <summary>One row of the background reads: its label and what it says.</summary>
/// <remarks>
/// <para>
/// A text row (<see cref="IsText"/>) holds two segments, the mark and the text, as <c>kyberware status</c> words the
/// same readout; a text that does not fit may continue on a second line.
/// </para>
/// <para>
/// Any other row holds units, such as <c>✓ 96 delivered</c> (a symbol segment and a text segment) or a note, with a
/// <see cref="Separator"/> segment before every unit but the first. Units whose segments are
/// <see cref="PanelSegment.Optional"/> are left out from the right when the row would not fit; such a row never wraps.
/// </para>
/// </remarks>
/// <param name="Label">The label, for example <c>Webhooks</c>.</param>
/// <param name="Segments">The segments.</param>
/// <param name="IsText">Whether the row is a mark and one text.</param>
internal sealed record RowView(string Label, IReadOnlyList<PanelSegment> Segments, bool IsText)
{
    /// <summary>The text of the segment that separates two units of a row that is not a text row.</summary>
    public const string Separator = "  ";
}
