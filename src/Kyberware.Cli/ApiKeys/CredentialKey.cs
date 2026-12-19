using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.ApiKeys;

/// <summary>Which API key this invocation sends, by its public prefix.</summary>
internal static class CredentialKey
{
    /// <summary>
    /// The prefix of the credential the invocation sends, from a credential store or from
    /// <c>KYBERWARE_API_KEY</c>.
    /// </summary>
    /// <param name="profile">The resolved profile.</param>
    /// <returns>
    /// The prefix, or <see langword="null"/> when there is no credential or it is not an API key. A token session
    /// (single sign-on) has no credential string, so it never sends an API key and gets <see langword="null"/>.
    /// </returns>
    public static string? PrefixInUse(ResolvedProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return ApiKeyShape.TryGetPrefix(profile.Credential, out string? prefix) ? prefix : null;
    }
}
