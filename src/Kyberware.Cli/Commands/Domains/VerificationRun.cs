using System.Globalization;

using Kyberware.Cli.Domains;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// One check run of a domain, rebuilt from its history: the rows of
/// <c>GET /api/v1/domains/{id}/verifications</c> that share a <c>checked_at</c> (a run records one row
/// per check kind).
/// </summary>
/// <param name="CheckedAt">When the run happened.</param>
/// <param name="Records">The rows of the run, in the server's order.</param>
internal sealed record VerificationRun(DateTimeOffset CheckedAt, IReadOnlyList<DomainVerificationRecord> Records)
{
    /// <summary>The check kinds of a run, in the order the history shows them: DNS, HTTPS, Apple file, Android file.</summary>
    public static IReadOnlyList<string> Kinds { get; } =
        [DomainState.DnsKind, DomainState.TlsKind, DomainState.AasaKind, DomainState.AssetlinksKind];

    /// <summary>Groups history rows into runs by equal <c>checked_at</c>.</summary>
    /// <param name="records">The rows, newest first as the server lists them.</param>
    /// <returns>The runs, newest first; the rows of each run keep their order.</returns>
    public static List<VerificationRun> Group(IReadOnlyList<DomainVerificationRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        return records
            .OfType<DomainVerificationRecord>()
            .GroupBy(record => record.CheckedAt)
            .Select(group => new VerificationRun(group.Key, group.ToList()))
            .OrderByDescending(run => run.CheckedAt)
            .ToList();
    }

    /// <summary>The row of one check kind.</summary>
    /// <param name="kind">The kind, for example <c>aasa</c>.</param>
    /// <returns>The first row of that kind, or <see langword="null"/> when the run has none.</returns>
    public DomainVerificationRecord? Find(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);

        string wanted = DomainState.Normalize(kind);
        return Records.FirstOrDefault(record =>
            string.Equals(DomainState.Normalize(record.Kind ?? string.Empty), wanted, StringComparison.Ordinal));
    }

    /// <summary>
    /// The table cell of one check kind: the display word of its status, then <c> (HTTP &lt;n&gt;)</c>
    /// when the status is not <c>ok</c> and the server recorded an HTTP status, then <c> (redirected)</c>
    /// when a redirect was seen.
    /// </summary>
    /// <param name="kind">The kind, for example <c>aasa</c>.</param>
    /// <returns>
    /// For example <c>failed (HTTP 404)</c>; <see langword="null"/> (shown as <c>-</c>) when the run has
    /// no row of that kind.
    /// </returns>
    public string? Cell(string kind)
    {
        DomainVerificationRecord? record = Find(kind);
        if (record is null)
        {
            return null;
        }

        string status = record.Status ?? string.Empty;
        string cell = DomainState.CheckWord(status);
        if (DomainState.Normalize(status) != DomainState.Ok && record.HttpStatus is int http)
        {
            cell += " (HTTP " + http.ToString(CultureInfo.InvariantCulture) + ")";
        }

        if (record.RedirectCount > 0)
        {
            cell += " (redirected)";
        }

        return cell;
    }
}
