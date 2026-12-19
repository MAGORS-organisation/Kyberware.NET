namespace Kyberware.Cli.Abuse;

/// <summary>Which reports a list or lookup reads: the scope, the one status of <see cref="ReportScope.One"/>, and the cap per status.</summary>
/// <param name="Scope">The statuses to read.</param>
/// <param name="Status">The status of <see cref="ReportScope.One"/>, in lower case; <see langword="null"/> for the other scopes.</param>
/// <param name="Limit">How many reports to read per status, 1 to <see cref="AbuseApi.MaxLimit"/>.</param>
internal sealed record ReportSelection(ReportScope Scope, string? Status, int Limit)
{
    /// <summary>
    /// The statuses to read, in this order: <see cref="ReportStatus.Open"/>, <see cref="ReportStatus.All"/> or
    /// <see cref="ReportStatus.Closed"/> for those scopes, the one <see cref="Status"/> for <see cref="ReportScope.One"/>.
    /// </summary>
    public IReadOnlyList<string> Statuses => Scope switch
    {
        ReportScope.One => [Status ?? throw new InvalidOperationException("A selection of one status needs the status.")],
        ReportScope.All => ReportStatus.All,
        ReportScope.Closed => ReportStatus.Closed,
        _ => ReportStatus.Open,
    };
}
