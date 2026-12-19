namespace Kyberware.Cli.Output;

/// <summary>One line of a checklist, with the detail lines below it.</summary>
/// <param name="Mark">The mark that opens the line.</param>
/// <param name="Label">The name of the item, for example <c>DNS check</c>; plain text.</param>
/// <param name="Text">What the item says, for example <c>waiting for the TXT record</c>; plain text.</param>
/// <param name="Details">
/// The detail lines below the item, in order, for example <c>("next", "kyberware domains verify go.example.com")</c>;
/// empty for none. Labels and values are plain text.
/// </param>
internal sealed record ChecklistItem(
    ChecklistMark Mark,
    string Label,
    string Text,
    IReadOnlyList<(string Label, string Value)> Details);
