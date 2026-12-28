using Kyberware.Domain.Crypto;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;

using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Attribution;

/// <summary>What became of a request for a claim code.</summary>
public enum ClaimCodeIssueStatus
{
    /// <summary>The code is stored and may be shown.</summary>
    Issued = 0,

    /// <summary>The request names a link that this tenant does not have.</summary>
    LinkNotFound = 1,

    /// <summary>The click belongs to another tenant.</summary>
    ClickNotFound = 2,

    /// <summary>The consent mode does not allow this click to be linked to an installation.</summary>
    ForbiddenByConsentMode = 3,

    /// <summary>The text is no click identifier of this installation.</summary>
    ClickIdInvalid = 4,
}

/// <summary>The outcome of a request for a claim code.</summary>
/// <param name="Status">Whether a code was issued, and if not, why.</param>
/// <param name="Response">The code, only when <paramref name="Status"/> is
/// <see cref="ClaimCodeIssueStatus.Issued"/>.</param>
public readonly record struct ClaimCodeIssueOutcome(ClaimCodeIssueStatus Status, ClaimCodeResponse? Response);

/// <summary>
/// <c>POST /api/v1/claim-codes</c> — exchanges a click identifier for a claim code outside the interstitial.
/// </summary>
/// <remarks>
/// <para>
/// A claim code stores the click identifier, so this is linking and needs the consent mode <c>full</c>, exactly as a
/// login hint and a match do. The rule about the domain is theirs too: the domain of the clicked link decides, and
/// when that link is not known or not found, the strictest domain of the tenant.
/// </para>
/// <para>
/// An identifier that the codec refuses is not from an edge node of this installation, for example because of a typing error. It
/// gets no code: the app that redeems the code would get a match with full confidence and without a link. A click that is only
/// not stored yet gets one, because the edge node stores a click shortly after the redirect.
/// </para>
/// <para>
/// The request has no consent of the visitor, and it needs none. The edge puts the click identifier into a URL only
/// after the attribution consent, so a caller cannot know it without one, and the redemption asks for the consent of
/// the user again.
/// </para>
/// </remarks>
public sealed class IssueClaimCode
{
    /// <summary>Longest click identifier that a request can have.</summary>
    internal const int MaxClickIdLength = 128;

    /// <summary>The consent of the visitor that the click identifier implies.</summary>
    private static readonly ConsentSignal ConsentOfTheClick = new()
    {
        Analytics = true,
        Attribution = true,
        Source = "click_id",
    };

    private readonly IAttributionStore _store;
    private readonly IClickIdCodec _clickIds;
    private readonly IClickLookup _clicks;
    private readonly ClaimCodeService _claimCodes;
    private readonly AttributionMetrics _metrics;
    private readonly AttributionOptions _options;

    /// <summary>Creates the use case.</summary>
    /// <param name="store">Storage seam for links and consent modes.</param>
    /// <param name="clickIds">Click identifier codec; recovers the time of the click.</param>
    /// <param name="clicks">Click stream lookup, always with a bounded time window.</param>
    /// <param name="claimCodes">Draws and stores the code.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="options">Attribution options.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public IssueClaimCode(
        IAttributionStore store,
        IClickIdCodec clickIds,
        IClickLookup clicks,
        ClaimCodeService claimCodes,
        AttributionMetrics metrics,
        IOptions<AttributionOptions> options)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clickIds);
        ArgumentNullException.ThrowIfNull(clicks);
        ArgumentNullException.ThrowIfNull(claimCodes);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(options);

        _store = store;
        _clickIds = clickIds;
        _clicks = clicks;
        _claimCodes = claimCodes;
        _metrics = metrics;
        _options = options.Value;
    }

    /// <summary>Issues a code, unless the consent mode forbids it.</summary>
    /// <param name="tenantId">The tenant of the authenticated caller.</param>
    /// <param name="clickId">The click identifier as received.</param>
    /// <param name="linkId">
    /// The link that the caller names, if any. The tenant must have it, but it counts only while the click is not stored.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The code, or why there is none.</returns>
    public async Task<ClaimCodeIssueOutcome> ExecuteAsync(
        Guid tenantId,
        string clickId,
        long? linkId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clickId);

        if (!_clickIds.TryDecode(clickId, out DateTimeOffset clickedAt, out _))
        {
            return new ClaimCodeIssueOutcome(ClaimCodeIssueStatus.ClickIdInvalid, Response: null);
        }

        AttributedLink? link = linkId is long named ? await _store.FindLinkAsync(named, cancellationToken) : null;

        if (linkId is not null && link is null)
        {
            return new ClaimCodeIssueOutcome(ClaimCodeIssueStatus.LinkNotFound, Response: null);
        }

        TimeSpan half = TimeSpan.FromMinutes(_options.ClickWindowMinutes);
        ClickRecord? click = await _clicks.FindByClickIdAsync(clickId, clickedAt - half, clickedAt + half, cancellationToken);

        if (click is not null && click.TenantId != tenantId)
        {
            return new ClaimCodeIssueOutcome(ClaimCodeIssueStatus.ClickNotFound, Response: null);
        }

        // The stored click knows its link. The caller can leave the link out or name a wrong one.
        if (click is not null && click.LinkId != linkId)
        {
            linkId = click.LinkId;
            link = await _store.FindLinkAsync(click.LinkId, cancellationToken);
        }

        ConsentMode tenantMode = await _store.GetTenantConsentModeAsync(tenantId, cancellationToken);
        ConsentMode? domainMode = link is null
            ? await _store.GetStrictestDomainConsentModeAsync(tenantId, cancellationToken)
            : link.DomainConsentMode;

        if (!ConsentGate.Evaluate(tenantMode, domainMode, ConsentOfTheClick).AllowClickIdLinking)
        {
            _metrics.ClaimCode("consent_mode");

            return new ClaimCodeIssueOutcome(ClaimCodeIssueStatus.ForbiddenByConsentMode, Response: null);
        }

        return new ClaimCodeIssueOutcome(
            ClaimCodeIssueStatus.Issued,
            await _claimCodes.IssueAsync(tenantId, clickId, linkId, cancellationToken));
    }
}
