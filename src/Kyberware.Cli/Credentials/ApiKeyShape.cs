using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// The shape of a Kyberware control-plane API key, <c>&lt;name&gt;_&lt;prefix&gt;_&lt;secret&gt;</c>: a
/// name field set by the server's configuration (<c>kyberware</c> by default, so it is never
/// hard-coded here), a public 8-character base62 prefix and a 43-character base62 secret.
/// </summary>
/// <remarks>
/// Only the prefix is ever shown. No message here repeats the key or any part of the secret.
/// </remarks>
internal static partial class ApiKeyShape
{
    /// <summary>What replaces a key in a text.</summary>
    public const string Redacted = "[redacted]";
    /// <summary>The character between the three fields.</summary>
    public const char FieldSeparator = '_';

    /// <summary>The length of the public prefix.</summary>
    public const int PrefixLength = 8;

    /// <summary>The length of the secret.</summary>
    public const int SecretLength = 43;

    /// <summary>The longest name field accepted.</summary>
    public const int MaxNameLength = 32;

    /// <summary>Explains the shape to the user.</summary>
    public const string Rule =
        "A Kyberware API key has three parts separated by '_': a name such as kyberware, "
        + "an 8-character prefix and a 43-character secret.";

    /// <summary>Reads the public prefix of a key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="prefix">The middle field when the key has the right shape.</param>
    /// <returns><see langword="true"/> when the key has the right shape.</returns>
    public static bool TryGetPrefix([NotNullWhen(true)] string? key, [NotNullWhen(true)] out string? prefix)
    {
        prefix = null;
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        string[] fields = key.Split(FieldSeparator);
        if (fields.Length != 3
            || fields[0].Length is 0 or > MaxNameLength
            || !IsAlphanumeric(fields[0])
            || fields[1].Length != PrefixLength
            || !IsAlphanumeric(fields[1])
            || fields[2].Length != SecretLength
            || !IsAlphanumeric(fields[2]))
        {
            return false;
        }

        prefix = fields[1];
        return true;
    }

    /// <summary>Reads the public prefix of a key, or explains why the value is not a key.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The public prefix.</returns>
    /// <exception cref="CliException">The value is not a key (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string RequirePrefix(string? key)
    {
        if (!TryGetPrefix(key, out string? prefix))
        {
            throw new CliException(
                "This is not a Kyberware API key. " + Rule,
                ExitCodes.Usage,
                "Copy the whole key exactly as it was shown when it was issued.");
        }

        return prefix;
    }

    /// <summary>
    /// Whether a command-line token looks enough like a key to be hidden from error messages: three
    /// fields with an 8-character middle field and a long last field.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <returns><see langword="true"/> when the token should not be repeated.</returns>
    public static bool LooksLikeKey(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        // A key can arrive glued to an option, as in --server=<key>.
        int glued = token.IndexOf('=', StringComparison.Ordinal);
        string value = glued >= 0 ? token[(glued + 1)..] : token;
        string[] fields = value.Split(FieldSeparator);
        return fields.Length == 3 && fields[1].Length == PrefixLength && fields[2].Length >= 20;
    }

    /// <summary>
    /// Replaces everything in a text that has the shape of a key, wherever it stands: glued to other
    /// text with '_', pasted twice into one token, or inside quotes. A sign-in token in the shape of a JWT
    /// (three base64url parts, the first starting with <c>eyJ</c>) is replaced as well.
    /// </summary>
    /// <param name="text">The text, for example a parse error that repeats a command-line token.</param>
    /// <returns>The text with <see cref="Redacted"/> in place of every key and token.</returns>
    public static string RedactKeys(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // Tokens first: a part of a token may hold '_' and look like a key, which would leave the rest behind.
        return KeyPattern().Replace(TokenPattern().Replace(text, Redacted), Redacted);
    }

    /// <summary>
    /// A name of up to 32 base62 characters (possibly none, when a key pasted twice took the name
    /// of the second one into its secret), the 8-character prefix and a secret of at least 20.
    /// </summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("[A-Za-z0-9]{0,32}_[A-Za-z0-9]{8}_[A-Za-z0-9]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    /// <summary>
    /// A JWT: a base64url header that starts with <c>eyJ</c> (the encoding of <c>{"</c>), a payload of at least 8
    /// characters and a signature, which may be empty, separated by dots.
    /// </summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    /// <summary>Whether every character is an ASCII letter or digit (the base62 alphabet).</summary>
    /// <param name="value">The text.</param>
    /// <returns><see langword="true"/> when the text is base62.</returns>
    private static bool IsAlphanumeric(string value)
    {
        foreach (char c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
