namespace Kyberware.Crypto;

/// <summary>
/// What a key is for. A key is bound to one purpose so that compromising the
/// webhook key cannot be turned into the ability to mint click tokens. The table <c>signing_keys</c> has only
/// <see cref="Webhook"/> keys.
/// </summary>
public static class SigningKeyPurposes
{
    /// <summary>Keys that sign tokens.</summary>
    public const string Token = "token";

    /// <summary>Keys that sign outbound webhook payloads.</summary>
    public const string Webhook = "webhook";

    /// <summary>Keys behind the click identifier permutation and its MAC.</summary>
    public const string ClickId = "click_id";

    /// <summary>Keys behind the slug permutation.</summary>
    public const string Slug = "slug";

    /// <summary>Each purpose that a configured key can have.</summary>
    public static readonly string[] All = [Token, Webhook, ClickId, Slug];
}
