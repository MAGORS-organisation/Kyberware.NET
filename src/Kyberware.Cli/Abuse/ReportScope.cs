namespace Kyberware.Cli.Abuse;

/// <summary>Which report statuses a list or lookup reads (<see cref="ReportSelection"/>).</summary>
internal enum ReportScope
{
    /// <summary>The open statuses: <c>new</c>, <c>triaged</c> and <c>confirmed</c>; the default of both lists.</summary>
    Open,

    /// <summary>One status, named with <c>--status</c>.</summary>
    One,

    /// <summary>Every status, open and closed (<c>--all</c>).</summary>
    All,

    /// <summary>The closed statuses, <c>rejected</c> and <c>resolved</c>; only the short-form lookup reads them alone.</summary>
    Closed,
}
