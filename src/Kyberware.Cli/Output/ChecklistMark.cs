namespace Kyberware.Cli.Output;

/// <summary>
/// The mark that opens a line of a checklist (<see cref="IOutputWriter.WriteChecklist"/>). Each mark
/// is a symbol from <see cref="StatusSymbols"/> followed by text, so its meaning survives without
/// color.
/// </summary>
internal enum ChecklistMark
{
    /// <summary>Done or in order: <c>✓</c> in green.</summary>
    Done,

    /// <summary>Needs the user's attention: <c>!</c> in yellow.</summary>
    Attention,

    /// <summary>Failed: <c>✗</c> in red.</summary>
    Failed,

    /// <summary>Still open, optional or not visible: a dim <c>·</c>.</summary>
    Open,
}
