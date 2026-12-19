namespace Kyberware.Cli.Overview;

/// <summary>
/// The state of one item of <c>kyberware status</c> (<see cref="StatusItem"/>). Serialized in snake
/// case: <c>ok</c>, <c>attention</c>, <c>failed</c>, <c>unknown</c>, <c>todo</c>, <c>not_visible</c>,
/// <c>none</c>. <see cref="Attention"/>, <see cref="Failed"/> and <see cref="Unknown"/> make the report
/// need attention.
/// </summary>
internal enum StatusState
{
    /// <summary>Done or in order (✓).</summary>
    Ok,

    /// <summary>Works, but something needs the user's attention (!).</summary>
    Attention,

    /// <summary>Broken (✗).</summary>
    Failed,

    /// <summary>Could not be read because the server answered with an error (!).</summary>
    Unknown,

    /// <summary>A setup step still to do (·).</summary>
    Todo,

    /// <summary>The key may not read it, or the server does not report it (·).</summary>
    NotVisible,

    /// <summary>Nothing to check, for example no webhooks set up (·).</summary>
    None,
}
