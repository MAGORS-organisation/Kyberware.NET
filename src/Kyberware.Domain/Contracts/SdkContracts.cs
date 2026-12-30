using System.Collections.ObjectModel;

namespace Kyberware.Domain.Contracts;

/// <summary>Body of <c>POST /v1/resolve</c>.</summary>
public sealed record ResolveRequestDto
{
    /// <summary>
    /// The installation ID that the SDK made and stored. By default, it has 1 to 128 characters
    /// (<c>Kyberware:Attribution:MaxInstallIdLength</c>), without white space, control characters, and slashes. The text
    /// <c>.</c> is not permitted, and neither is <c>..</c>.
    /// </summary>
    public required string InstallId { get; init; }

    /// <summary>The platform of the app: <c>ios</c>, <c>android</c>, <c>desktop</c> or <c>other</c>.</summary>
    public required string Platform { get; init; }

    /// <summary>The version of the app. Only the first 64 characters are stored.</summary>
    public string? AppVersion { get; init; }

    /// <summary>The version of the operating system.</summary>
    public string? OsVersion { get; init; }

    /// <summary>
    /// The text of the Google Play Install Referrer, without a change. It permits a deterministic match on Android. Only the
    /// first 1,024 characters count.
    /// </summary>
    public string? Referrer { get; init; }

    /// <summary>
    /// The claim code that the user typed from the interstitial. It permits a deterministic match on iOS. It has 6
    /// characters. Small letters, spaces, and hyphens make no difference.
    /// </summary>
    public string? ClaimCode { get; init; }

    /// <summary>
    /// The login key of the account, equal to <c>login_key</c> of <c>/v1/login-hints</c>. It permits a deterministic match
    /// on each platform. One with more than 256 characters is ignored. It is a secret of the account. Only your server makes it, as an
    /// HMAC with a secret key that is in no app and on no page. Your server gives it only to the person who is signed in. A
    /// plain hash of an e-mail address or of a user number is not sufficient, because each person can calculate it. This person
    /// can then connect an installation of the account with a different link. The control plane cannot check this.
    /// </summary>
    public string? LoginKey { get; init; }

    /// <summary>Signals of the device for a probabilistic match. Send them only with the attribution consent.</summary>
    public DeviceSignalsDto? Signals { get; init; }

    /// <summary>
    /// The decisions of the user about consent. In the consent mode <c>full</c>, the answer has a match only with the
    /// attribution consent. Without it, <c>matched</c> is <c>false</c>, but <c>expires_in</c> is not zero, so the SDK
    /// asks again when the user has given the consent.
    /// </summary>
    public ConsentDto? Consent { get; init; }
}

/// <summary>Body of <c>POST /v1/resolve-link</c>.</summary>
public sealed record ResolveLinkRequestDto
{
    /// <summary>
    /// The short URL that the app got from the operating system, for example <c>https://go.example.com/aB3xK9pQ</c>.
    /// </summary>
    public required string Url { get; init; }

    /// <summary>The installation ID, if there is one. It has the same characters as on <c>/v1/resolve</c>.</summary>
    public string? InstallId { get; init; }

    /// <summary>The platform of the app: <c>ios</c>, <c>android</c>, <c>desktop</c> or <c>other</c>.</summary>
    public string? Platform { get; init; }

    /// <summary>The version of the app, for a routing rule with <c>app_version</c>.</summary>
    public string? AppVersion { get; init; }
}

/// <summary>
/// Signals of the device for a probabilistic match. None of them identifies a device. Without the attribution consent,
/// the control plane does not use them.
/// </summary>
public sealed record DeviceSignalsDto
{
    /// <summary>BCP 47 language tag reported by the device, for example <c>sk-SK</c>.</summary>
    public string? Language { get; init; }

    /// <summary>Screen size as width by height in physical pixels, for example <c>1080x2400</c>.</summary>
    public string? Screen { get; init; }

    /// <summary>UTC offset in minutes at the time of the call.</summary>
    public int? TzOffset { get; init; }

    /// <summary>The model of the device, for example <c>Pixel 9</c>.</summary>
    public string? DeviceModel { get; init; }
}

/// <summary>The decisions of the user about consent.</summary>
public sealed record ConsentDto
{
    /// <summary>The analytics consent.</summary>
    public bool Analytics { get; init; }

    /// <summary>The attribution consent. Without it, the control plane connects no click with the installation.</summary>
    public bool Attribution { get; init; }

    /// <summary>When the user decided.</summary>
    public DateTimeOffset? Ts { get; init; }
}

/// <summary>
/// The answer of <c>POST /v1/resolve</c> and of <c>POST /v1/resolve-link</c>: which click it was, and how certain this
/// is.
/// </summary>
public sealed record ResolveResponseDto
{
    /// <summary>Whether there is a match. Without one, the app starts as usual.</summary>
    public required bool Matched { get; init; }

    /// <summary>
    /// How the control plane found the match: <c>none</c>, <c>install_referrer</c>, <c>login</c>, <c>claim_code</c>,
    /// <c>probabilistic</c> or <c>direct_open</c>.
    /// </summary>
    public required string MatchType { get; init; }

    /// <summary>How certain the match is, from 0.00 to 1.00. It is 1.00 for each deterministic match.</summary>
    public required decimal Confidence { get; init; }

    /// <summary>The identifier of the click.</summary>
    public string? ClickId { get; init; }

    /// <summary>The short link of the click.</summary>
    public ResolveLinkDto? Link { get; init; }

    /// <summary>Values for the app: the UTM parameters of the short link and the values of your own.</summary>
    public IReadOnlyDictionary<string, string> Params { get; init; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>
    /// For how many seconds the answer is valid. Zero says that it is final: an SDK asks again only with new evidence, for
    /// example a claim code or a new click. Without a consent, it is the time that is left for the install referrer: the
    /// SDK asks again after it, or as soon as the user has given the attribution consent.
    /// </summary>
    public int ExpiresIn { get; init; }
}

/// <summary>The short link of the click, with what an app needs to open the content.</summary>
public sealed record ResolveLinkDto
{
    /// <summary>The identifier of the short link. It is a text, because the number has 64 bits.</summary>
    public required string Id { get; init; }

    /// <summary>The deep link path that the app opens, for example <c>/promo/autumn</c>.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>The name of the campaign of the short link.</summary>
    public string? Campaign { get; init; }

    /// <summary>The title of the short link.</summary>
    public string? Title { get; init; }
}

/// <summary>Body of <c>POST /v1/events</c>.</summary>
public sealed record EventBatchDto
{
    /// <summary>Maximum number of events accepted in one batch.</summary>
    public const int MaxEventsPerBatch = 100;

    /// <summary>The installation ID. It has the same characters as on <c>/v1/resolve</c>.</summary>
    public required string InstallId { get; init; }

    /// <summary>The platform of the app. Kyberware uses it when it does not know the installation yet.</summary>
    public string? Platform { get; init; }

    /// <summary>The version of the app. Only the first 64 characters are stored.</summary>
    public string? AppVersion { get; init; }

    /// <summary>The events.</summary>
    public required IReadOnlyList<EventDto> Events { get; init; }
}

/// <summary>
/// One event of an app or a web page. An app sends <c>link_open</c> when the operating system opened it with a short
/// link: no other request tells Kyberware about this.
/// </summary>
public sealed record EventDto
{
    /// <summary>Event type: <c>link_open</c>, <c>first_open</c>, <c>session</c>, <c>conversion</c>
    /// or <c>custom</c>.</summary>
    public required string Type { get; init; }

    /// <summary>Name of a conversion or custom event, for example <c>purchase</c>. Only the first 128 characters are
    /// stored.</summary>
    public string? Name { get; init; }

    /// <summary>The URL that opened the app. Only the event <c>link_open</c> has it.</summary>
    public string? Url { get; init; }

    /// <summary>The value of a conversion. An event with a value outside the limits is not stored.</summary>
    public decimal? Value { get; init; }

    /// <summary>The ISO 4217 code of the currency of <c>value</c>, for example <c>EUR</c>.</summary>
    public string? Currency { get; init; }

    /// <summary>
    /// When the event happened on the device. Without it, the event has the time of the request. An event that is older than
    /// 30 days, or more than 5 minutes in the future, is not stored.
    /// </summary>
    public DateTimeOffset? Ts { get; init; }

    /// <summary>More values of your own.</summary>
    public IReadOnlyDictionary<string, string>? Properties { get; init; }
}

/// <summary>How many events of a batch the control plane stored.</summary>
public sealed record EventBatchAcceptedDto
{
    /// <summary>The number of the events that are stored. An event that an earlier request stored counts too.</summary>
    public required int Accepted { get; init; }

    /// <summary>
    /// The number of the events that it did not store, for example because of an unknown <c>type</c> or because
    /// <c>ts</c> is too old.
    /// </summary>
    public int Rejected { get; init; }
}

/// <summary>Body of <c>POST /v1/login-hints</c>.</summary>
public sealed record LoginHintRequestDto
{
    /// <summary>
    /// The login key of the account. It is a secret of the account. Only your server makes it, as an
    /// HMAC with a secret key that is in no app and on no page. Your server gives it only to the person who is signed in. A
    /// plain hash of an e-mail address or of a user number is not sufficient, because each person can calculate it. This person
    /// can then connect an installation of the account with a different link. The control plane cannot check this. It
    /// stores only a keyed hash of the login key.
    /// </summary>
    public required string LoginKey { get; init; }

    /// <summary>The identifier of the click: the value of the parameter <c>dl_cid</c>.</summary>
    public string? ClickId { get; init; }

    /// <summary>
    /// The short link of the click, as <c>https://host/slug</c>. The control plane uses it when <c>click_id</c> is
    /// absent, not valid, too old, or not stored yet.
    /// </summary>
    public string? Url { get; init; }

    /// <summary>The deep link path for the app. It counts only when the click and the short link have none.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>
    /// The decisions of the user about consent. Without the attribution consent, the control plane stores nothing.
    /// </summary>
    public ConsentDto? Consent { get; init; }
}

/// <summary>The answer of <c>POST /v1/login-hints</c>.</summary>
public sealed record LoginHintResponseDto
{
    /// <summary>Whether the control plane stored the login hint.</summary>
    public required bool Accepted { get; init; }

    /// <summary>Until when the login hint is valid, in UTC. Absent when <c>accepted</c> is <c>false</c>.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
