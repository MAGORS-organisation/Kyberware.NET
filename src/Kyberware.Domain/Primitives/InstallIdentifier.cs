using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Domain.Primitives;

/// <summary>
/// The one rule for an <c>install_id</c>: the SDK routes store an installation only under an identifier that
/// <c>DELETE /api/v1/privacy/installs/{install_id}</c> can erase.
/// </summary>
/// <remarks>
/// The erasure route reads the identifier from the URL path. There, the router decodes each escape but <c>%2F</c>, so an
/// identifier with <c>/</c> arrives as another one, and the segments <c>.</c> and <c>..</c> disappear from the path.
/// </remarks>
public static class InstallIdentifier
{
    /// <summary>The most characters (UTF-16 code units) that a deployment can permit. The erasure route accepts all of them.</summary>
    public const int MaxLength = 512;

    /// <summary>The message for an identifier that breaks the rule.</summary>
    /// <param name="maxLength">The most characters that the route accepts.</param>
    /// <returns>The rule in words.</returns>
    public static string Rule(int maxLength) => string.Create(
        CultureInfo.InvariantCulture,
        $"An install_id has 1 to {maxLength} characters, without white space, control characters and slashes, and it is not '.' or '..'.");

    /// <summary>Whether an installation can have this identifier.</summary>
    /// <param name="value">The identifier as received.</param>
    /// <param name="maxLength">The most characters that the route accepts.</param>
    /// <returns><see langword="true"/> when the identifier can be stored and erased.</returns>
    public static bool IsUsable([NotNullWhen(true)] string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maxLength || value is "." or "..")
        {
            return false;
        }

        foreach (char character in value)
        {
            if (character == '/' || char.IsWhiteSpace(character) || char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }
}
