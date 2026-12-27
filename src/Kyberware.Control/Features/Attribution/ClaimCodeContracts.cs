namespace Kyberware.Control.Features.Attribution;

/// <summary>Body of <c>POST /api/v1/claim-codes</c>.</summary>
/// <remarks>
/// The server has the click identifier from the <c>dl_cid</c> parameter of the visitor. It exchanges it
/// for a code because the code is the only deferred channel iOS leaves that does not need the user to
/// be signed in.
/// </remarks>
public sealed record IssueClaimCodeRequest
{
    /// <summary>The identifier of the click: the value of the parameter <c>dl_cid</c>, without a change.</summary>
    public required string ClickId { get; init; }

    /// <summary>
    /// The short link of the click. It is a text, because the number has 64 bits. It must be a short link of your
    /// tenant. It counts only while the click is not stored, because a stored click knows its short link.
    /// </summary>
    public string? LinkId { get; init; }
}

/// <summary>A new claim code. Only this answer has it: the control plane stores only a keyed hash.</summary>
public sealed record ClaimCodeResponse
{
    /// <summary>
    /// The code to display. It has 6 characters, and none that looks like a different one, for example no <c>0</c> and
    /// no <c>O</c>.
    /// </summary>
    public required string Code { get; init; }

    /// <summary>Until when the code is valid, in UTC.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Seconds until <c>expires_at</c>, so the page can count down without a clock
    /// of its own.</summary>
    public required int ExpiresIn { get; init; }
}
