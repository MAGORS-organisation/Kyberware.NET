using Kyberware.Cli.Domains;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>
/// The serve state of a link as the edge sees it, in the server's own order
/// (<c>LinkSnapshot.GetServeState</c>): quarantined, then archived, then scheduled, then expired, else
/// active. Also the warnings that say what the edge answers for a link that is not servable, and for
/// a link on a switched-off domain.
/// </summary>
internal static class LinkStatus
{
    /// <summary>The link is served.</summary>
    public const string Active = "active";

    /// <summary>The link starts later; the edge answers 404 until then.</summary>
    public const string Scheduled = "scheduled";

    /// <summary>The link expired; the edge answers 404 or redirects to the expired URL.</summary>
    public const string Expired = "expired";

    /// <summary>The link is switched off; the edge answers 404.</summary>
    public const string Archived = "archived";

    /// <summary>The link is withdrawn after an abuse report; the edge answers 410 Gone.</summary>
    public const string Quarantined = "quarantined";

    /// <summary>The status of a link at an instant.</summary>
    /// <param name="link">The link.</param>
    /// <param name="now">The instant, normally <see cref="CliContext.Now"/>.</param>
    /// <returns>One of <see cref="Active"/>, <see cref="Scheduled"/>, <see cref="Expired"/>, <see cref="Archived"/> or <see cref="Quarantined"/>.</returns>
    public static string Of(LinkResponse link, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(link);

        if (link.QuarantinedAt is not null)
        {
            return Quarantined;
        }

        if (!link.IsActive)
        {
            return Archived;
        }

        if (link.StartsAt is DateTimeOffset startsAt && now < startsAt)
        {
            return Scheduled;
        }

        if (link.ExpiresAt is DateTimeOffset expiresAt && now >= expiresAt)
        {
            return Expired;
        }

        return Active;
    }

    /// <summary>What the edge answers for a link that is not servable.</summary>
    /// <param name="link">The link.</param>
    /// <param name="now">The instant.</param>
    /// <param name="zone">The zone the times are shown in.</param>
    /// <returns>The warning sentence, or <see langword="null"/> for an active link.</returns>
    public static string? ServeWarning(LinkResponse link, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(zone);

        return Of(link, now) switch
        {
            Quarantined => "The link is quarantined because of an abuse report, so the edge answers 410 Gone to every client.",
            Archived => "The link is archived, so the edge answers 404 to every client.",
            Scheduled => "The link starts at " + DisplayFormat.Timestamp(link.StartsAt!.Value, zone) + "; until then the edge answers 404.",
            Expired => string.IsNullOrWhiteSpace(link.ExpiredUrl)
                ? "The link expired at " + DisplayFormat.Timestamp(link.ExpiresAt!.Value, zone) + "; the edge now answers 404."
                : "The link expired at " + DisplayFormat.Timestamp(link.ExpiresAt!.Value, zone) + "; the edge now redirects to "
                    + link.ExpiredUrl + ".",
            _ => null,
        };
    }

    /// <summary>
    /// The warning for a link whose domain is switched off. A domain that waits for its DNS TXT record
    /// (<c>DomainState.IsWaitingForDns</c>) serves the link once <c>kyberware domains verify</c>
    /// succeeds, which the warning names.
    /// </summary>
    /// <param name="domain">The link's domain, or <see langword="null"/> when it is not known.</param>
    /// <returns>The warning sentence, or <see langword="null"/> for an active or unknown domain.</returns>
    public static string? DomainWarning(DomainResponse? domain)
    {
        if (domain is not { IsActive: false })
        {
            return null;
        }

        return DomainState.IsWaitingForDns(domain)
            ? "The domain " + domain.Host + " is waiting for its DNS TXT record, so the edge answers 404 for this link until"
                + " `kyberware domains verify " + domain.Host + "` succeeds."
            : "The domain " + domain.Host + " is switched off, so the edge answers 404 for this link.";
    }
}
