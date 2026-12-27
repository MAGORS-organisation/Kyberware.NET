namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// Body of <c>POST /api/v1/claim-codes</c>: a server of the tenant asking for the six characters it will
/// show the user on a page of its own (S3).
/// </summary>
/// <remarks>
/// The server has the click identifier from the <c>dl_cid</c> parameter of the visitor. It exchanges it
/// for a code because the code is the only deferred channel iOS leaves that does not need the user to
/// be signed in.
/// </remarks>
public sealed record IssueClaimCodeRequest
{
    /// <summary>Identifier of the click the code will stand for: the value of <c>dl_cid</c>, without a change.</summary>
    public required string ClickId { get; init; }

    /// <summary>Link the click belongs to, as a string because the value is a 64 bit identifier. It must be a
    /// link of the tenant, but it counts only while the click is not stored: a stored click knows its link.</summary>
    public string? LinkId { get; init; }
}

/// <summary>
/// A freshly issued claim code. The plaintext code appears here and nowhere else: storage keeps
/// only its keyed hash.
/// </summary>
public sealed record ClaimCodeResponse
{
    /// <summary>The code to display, six characters from the homoglyph-free alphabet.</summary>
    public required string Code { get; init; }

    /// <summary>When the code stops being redeemable, in UTC.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Seconds until <c>expires_at</c>, so the page can count down without a clock
    /// of its own.</summary>
    public required int ExpiresIn { get; init; }
}
