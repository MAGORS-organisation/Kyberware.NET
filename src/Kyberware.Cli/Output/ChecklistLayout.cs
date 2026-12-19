namespace Kyberware.Cli.Output;

/// <summary>
/// The column widths of a checklist, shared by every checklist of one screen so that their texts and
/// details start in the same columns.
/// </summary>
/// <param name="LabelWidth">The width the item labels are padded to, separating space included.</param>
/// <param name="DetailLabelWidth">The width the detail labels are padded to, separating spaces included.</param>
internal sealed record ChecklistLayout(int LabelWidth, int DetailLabelWidth)
{
    /// <summary>Spaces between the longest item label and its text.</summary>
    private const int LabelGap = 3;

    /// <summary>Spaces between the longest detail label and its value.</summary>
    private const int DetailLabelGap = 2;

    /// <summary>
    /// The layout of checklists written one below the other: the longest item label of all of them
    /// plus three spaces, and the longest detail label plus two.
    /// </summary>
    /// <param name="lists">The items of every checklist on the screen.</param>
    /// <returns>The layout.</returns>
    public static ChecklistLayout For(params IReadOnlyList<ChecklistItem>[] lists)
    {
        ArgumentNullException.ThrowIfNull(lists);

        int label = 0;
        int detailLabel = 0;
        foreach (IReadOnlyList<ChecklistItem> items in lists)
        {
            ArgumentNullException.ThrowIfNull(items);
            foreach (ChecklistItem item in items)
            {
                label = Math.Max(label, item.Label.Length);
                foreach ((string detail, _) in item.Details)
                {
                    detailLabel = Math.Max(detailLabel, detail.Length);
                }
            }
        }

        return new ChecklistLayout(label + LabelGap, detailLabel + DetailLabelGap);
    }
}
