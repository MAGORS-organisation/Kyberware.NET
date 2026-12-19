using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Domains;

/// <summary>
/// What the CLI reads from a <see cref="DomainResponse"/>: the ownership state, the status words, the
/// display words of the check statuses and kinds, and the default domain of a list.
/// </summary>
/// <remarks>
/// A domain counts as verified once <c>ownership_verified_at</c> is set; else it is waiting for its
/// DNS TXT record when the server sent <c>ownership_txt_host</c>; else the server asks for no record.
/// The edge serves links and app association files only for active domains.
/// </remarks>
internal static class DomainState
{
    /// <summary>The check status of a passed check.</summary>
    public const string Ok = "ok";

    /// <summary>The check status of a tolerated problem.</summary>
    public const string Warning = "warning";

    /// <summary>The check status of a failed check.</summary>
    public const string Failed = "failed";

    /// <summary>The check status of a domain that was not checked yet.</summary>
    public const string Pending = "pending";

    /// <summary>The check kind of the DNS resolution check.</summary>
    public const string DnsKind = "dns";

    /// <summary>The check kind of the HTTPS check.</summary>
    public const string TlsKind = "tls";

    /// <summary>The check kind of the Apple app association file.</summary>
    public const string AasaKind = "aasa";

    /// <summary>The check kind of the Android asset links file.</summary>
    public const string AssetlinksKind = "assetlinks";

    /// <summary>The check kind of the DNS ownership record.</summary>
    public const string OwnershipKind = "ownership";

    /// <summary>Where a domain stands with the DNS ownership check.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns>
    /// <see cref="OwnershipState.Verified"/> when <c>ownership_verified_at</c> is set; else
    /// <see cref="OwnershipState.Pending"/> when <c>ownership_txt_host</c> is present; else
    /// <see cref="OwnershipState.NotRequired"/>.
    /// </returns>
    public static OwnershipState Ownership(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        if (domain.OwnershipVerifiedAt is not null)
        {
            return OwnershipState.Verified;
        }

        return domain.OwnershipTxtHost is not null ? OwnershipState.Pending : OwnershipState.NotRequired;
    }

    /// <summary>Whether a domain is switched off because it still waits for its DNS TXT record.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns><see langword="true"/> when the ownership is pending and the domain is inactive.</returns>
    public static bool IsWaitingForDns(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        return !domain.IsActive && Ownership(domain) == OwnershipState.Pending;
    }

    /// <summary>The status word of a domain, as the list and the details show it.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns>
    /// <c>waiting for DNS</c>, <c>switched off</c>, <c>active, ownership not verified</c> or <c>active</c>.
    /// </returns>
    public static string Describe(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        bool pending = Ownership(domain) == OwnershipState.Pending;
        return (domain.IsActive, pending) switch
        {
            (false, true) => "waiting for DNS",
            (false, false) => "switched off",
            (true, true) => "active, ownership not verified",
            (true, false) => "active",
        };
    }

    /// <summary>Whether a stored check of a domain failed: HTTPS, the Apple file or the Android file.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns>
    /// <see langword="true"/> when <c>tls_status</c>, <c>aasa_status</c> or <c>assetlinks_status</c> is
    /// <c>failed</c>.
    /// </returns>
    public static bool HasFailedCheck(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        return IsFailed(domain.TlsStatus) || IsFailed(domain.AasaStatus) || IsFailed(domain.AssetlinksStatus);
    }

    /// <summary>The ownership row of <c>domains get</c>.</summary>
    /// <param name="domain">The domain.</param>
    /// <param name="zone">The zone the verification time is shown in.</param>
    /// <returns>
    /// <c>verified &lt;local time&gt;</c>, <c>waiting for the TXT record</c> or <c>not required on this server</c>.
    /// </returns>
    public static string OwnershipText(DomainResponse domain, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(zone);

        return Ownership(domain) switch
        {
            OwnershipState.Verified => "verified " + DisplayFormat.Timestamp(domain.OwnershipVerifiedAt!.Value, zone),
            OwnershipState.Pending => "waiting for the TXT record",
            _ => "not required on this server",
        };
    }

    /// <summary>The display word of a check status.</summary>
    /// <param name="status">The status as the server sent it.</param>
    /// <returns><c>ok</c>, <c>warning</c>, <c>failed</c>, <c>not checked</c> for <c>pending</c>, else the status as sent.</returns>
    public static string CheckWord(string status)
    {
        ArgumentNullException.ThrowIfNull(status);

        return Normalize(status) switch
        {
            Ok => "ok",
            Warning => "warning",
            Failed => "failed",
            Pending => "not checked",
            _ => status,
        };
    }

    /// <summary>The display name of a check kind.</summary>
    /// <param name="kind">The kind as the server sent it.</param>
    /// <returns>
    /// <c>DNS</c>, <c>HTTPS</c>, <c>Apple file</c>, <c>Android file</c>, <c>DNS ownership</c>, else the kind as sent.
    /// </returns>
    public static string KindName(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);

        return Normalize(kind) switch
        {
            DnsKind => "DNS",
            TlsKind => "HTTPS",
            AasaKind => "Apple file",
            AssetlinksKind => "Android file",
            OwnershipKind => "DNS ownership",
            _ => kind,
        };
    }

    /// <summary>The domain new links go to.</summary>
    /// <param name="domains">The domains of the workspace.</param>
    /// <returns>The first domain marked default; else the only domain; else <see langword="null"/>.</returns>
    public static DomainResponse? DefaultOf(IReadOnlyList<DomainResponse> domains)
    {
        ArgumentNullException.ThrowIfNull(domains);

        DomainResponse? marked = domains.FirstOrDefault(domain => domain.IsDefault);
        if (marked is not null)
        {
            return marked;
        }

        return domains.Count == 1 ? domains[0] : null;
    }

    /// <summary>A status or kind as the comparisons above use it: trimmed and lower-case.</summary>
    /// <param name="value">The value as sent.</param>
    /// <returns>The normalized value.</returns>
    internal static string Normalize(string value) => value.Trim().ToLowerInvariant();

    /// <summary>Whether a stored check status is <c>failed</c>, ignoring case and surrounding spaces.</summary>
    /// <param name="status">The status as sent, or <see langword="null"/> when the server sent none.</param>
    /// <returns><see langword="true"/> for <c>failed</c>.</returns>
    private static bool IsFailed(string? status) =>
        string.Equals(Normalize(status ?? string.Empty), Failed, StringComparison.Ordinal);
}
