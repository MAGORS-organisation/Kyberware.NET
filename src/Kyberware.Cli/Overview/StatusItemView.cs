using Kyberware.Cli.Output;

namespace Kyberware.Cli.Overview;

/// <summary>
/// How a <see cref="StatusItem"/> appears in a table: a checklist line with its mark, label and text,
/// and the detail lines below it (<c>name</c>, <c>type</c> and <c>value</c> of the DNS record, then
/// <c>next</c>, each <c>then</c> and <c>or</c>). The commands in the details stay plain: they are the
/// values to copy.
/// </summary>
internal static class StatusItemView
{
    /// <summary>The detail label of the DNS record name.</summary>
    public const string NameLabel = "name";

    /// <summary>The detail label of the DNS record type.</summary>
    public const string TypeLabel = "type";

    /// <summary>The detail label of the DNS record value.</summary>
    public const string ValueLabel = "value";

    /// <summary>The detail label of <see cref="StatusItem.Next"/>.</summary>
    public const string NextLabel = "next";

    /// <summary>The detail label of each command in <see cref="StatusItem.Then"/>.</summary>
    public const string ThenLabel = "then";

    /// <summary>The detail label of <see cref="StatusItem.Or"/>.</summary>
    public const string OrLabel = "or";

    /// <summary>The checklist line of an item.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The line with its details.</returns>
    public static ChecklistItem ToChecklist(StatusItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        List<(string Label, string Value)> details = [];
        if (item.DnsRecord is { } record)
        {
            details.Add((NameLabel, record.Name));
            details.Add((TypeLabel, record.Type));
            details.Add((ValueLabel, record.Value));
        }

        if (item.Next is { } next)
        {
            details.Add((NextLabel, next));
        }

        foreach (string then in item.Then ?? [])
        {
            details.Add((ThenLabel, then));
        }

        if (item.Or is { } alternative)
        {
            details.Add((OrLabel, alternative));
        }

        return new ChecklistItem(MarkOf(item.State), item.Label, item.Summary, details);
    }

    /// <summary>The checklist lines of items, in order.</summary>
    /// <param name="items">The items.</param>
    /// <returns>The lines.</returns>
    public static IReadOnlyList<ChecklistItem> ToChecklist(IReadOnlyList<StatusItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return [.. items.Select(item => ToChecklist(item))];
    }

    /// <summary>
    /// The mark of a state: ✓ for <see cref="StatusState.Ok"/>; ! for <see cref="StatusState.Attention"/>
    /// and <see cref="StatusState.Unknown"/>; ✗ for <see cref="StatusState.Failed"/>; a dim · for
    /// <see cref="StatusState.Todo"/>, <see cref="StatusState.NotVisible"/> and
    /// <see cref="StatusState.None"/>.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <returns>The mark.</returns>
    public static ChecklistMark MarkOf(StatusState state) => state switch
    {
        StatusState.Ok => ChecklistMark.Done,
        StatusState.Attention or StatusState.Unknown => ChecklistMark.Attention,
        StatusState.Failed => ChecklistMark.Failed,
        _ => ChecklistMark.Open,
    };

    /// <summary>
    /// The state as the documents write it: <c>ok</c>, <c>attention</c>, <c>failed</c>, <c>unknown</c>,
    /// <c>todo</c>, <c>not_visible</c>, <c>none</c>.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <returns>The name.</returns>
    public static string StateName(StatusState state) => state switch
    {
        StatusState.Ok => "ok",
        StatusState.Attention => "attention",
        StatusState.Failed => "failed",
        StatusState.Unknown => "unknown",
        StatusState.Todo => "todo",
        StatusState.NotVisible => "not_visible",
        StatusState.None => "none",
        _ => state.ToString(),
    };

    /// <summary>
    /// Whether a state makes the report need attention: <see cref="StatusState.Attention"/>,
    /// <see cref="StatusState.Failed"/> or <see cref="StatusState.Unknown"/>.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <returns><see langword="true"/> when the item needs attention.</returns>
    public static bool NeedsAttention(StatusState state) =>
        state is StatusState.Attention or StatusState.Failed or StatusState.Unknown;
}
