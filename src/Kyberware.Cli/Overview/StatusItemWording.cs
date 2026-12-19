using Kyberware.Cli.Commands;
using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Overview;

/// <summary>
/// The wording of the status rows for a token session (single sign-on): such a caller has a role and
/// no API key scopes, so the texts that name "this key" or a scope are told about the sign-in and the
/// role instead. <c>kyberware status</c> and the <c>watch</c> panel word the same readouts alike
/// through this one function.
/// </summary>
internal static class StatusItemWording
{
    /// <summary>The text of a readout the token session may not see.</summary>
    public const string NotVisibleToSignIn = "not visible to this sign-in";

    /// <summary>The text of the API keys and webhooks readouts the role of a token session may not see.</summary>
    public const string RoleMayNotSeeThem = "your role may not see them (needs the admin or owner role)";

    /// <summary>
    /// An item worded for the credential of the session. For an API key, or no credential, the item
    /// is returned as it is. For a token session, a summary of <see cref="AuthCommands.NotVisible"/> or
    /// <see cref="HealthChecks.LinksReadText"/> becomes <see cref="NotVisibleToSignIn"/>, and
    /// <see cref="HealthChecks.KeysReadText"/> becomes <see cref="RoleMayNotSeeThem"/>; the same after
    /// <see cref="StatusItem.OptionalPrefix"/>, which is kept. Every other item is returned as it is.
    /// </summary>
    /// <param name="item">The item as built for an API key.</param>
    /// <param name="kind">The credential of the session.</param>
    /// <returns>The item, reworded where it names a key.</returns>
    public static StatusItem ForCredential(StatusItem item, CredentialKind kind)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (kind != CredentialKind.Token)
        {
            return item;
        }

        string? summary = ForToken(item.Summary);
        if (summary is null && item.Summary.StartsWith(StatusItem.OptionalPrefix, StringComparison.Ordinal))
        {
            string? rest = ForToken(item.Summary[StatusItem.OptionalPrefix.Length..]);
            summary = rest is null ? null : StatusItem.OptionalPrefix + rest;
        }

        return summary is null ? item : item with { Summary = summary };
    }

    /// <summary>The token wording of a summary that names a key, or <see langword="null"/> for any other summary.</summary>
    /// <param name="summary">The summary without <see cref="StatusItem.OptionalPrefix"/>.</param>
    /// <returns>The new summary, or <see langword="null"/>.</returns>
    private static string? ForToken(string summary) => summary switch
    {
        AuthCommands.NotVisible or HealthChecks.LinksReadText => NotVisibleToSignIn,
        HealthChecks.KeysReadText => RoleMayNotSeeThem,
        _ => null,
    };
}
