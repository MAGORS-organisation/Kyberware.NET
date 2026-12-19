using System.Text;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// Builds the command lines that <see cref="MacKeychainStore"/> writes to <c>/usr/bin/security -i</c>.
/// </summary>
/// <remarks>
/// <para>
/// In interactive mode <c>security</c> reads one line per command (at most 4095 characters; a longer
/// line is cut) and splits it into arguments itself: whitespace separates arguments, an argument that
/// starts with a double or a single quote runs to the next quote of the same kind, and a backslash
/// makes the next character literal both inside and outside quotes. There is no escape sequence such
/// as <c>\n</c>, so a line break can never be part of an argument.
/// </para>
/// <para>
/// Every argument is therefore written in double quotes with each <c>"</c> and <c>\</c> preceded by a
/// backslash. Running the commands through standard input keeps the credential out of the process list.
/// </para>
/// </remarks>
internal static class KeychainCommandLine
{
    /// <summary>The longest command line <c>security -i</c> reads without cutting it.</summary>
    public const int MaxLineLength = 4095;

    /// <summary>Quotes one argument for the <c>security -i</c> parser.</summary>
    /// <param name="value">The argument. It must not contain a line break or a NUL character.</param>
    /// <returns>The argument in double quotes, with <c>"</c> and <c>\</c> escaped.</returns>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Contains('\n', StringComparison.Ordinal)
            || value.Contains('\r', StringComparison.Ordinal)
            || value.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("A security -i argument cannot contain a line break or a NUL character.", nameof(value));
        }

        StringBuilder builder = new(value.Length + 8);
        builder.Append('"');
        foreach (char c in value)
        {
            if (c is '"' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>The command that creates or updates a generic password.</summary>
    /// <param name="service">The service name.</param>
    /// <param name="account">The account name.</param>
    /// <param name="password">The password.</param>
    /// <returns>The command line without the trailing line break.</returns>
    public static string AddGenericPassword(string service, string account, string password) =>
        "add-generic-password -U -s " + Quote(service) + " -a " + Quote(account) + " -w " + Quote(password);

    /// <summary>The command that prints a generic password to standard output.</summary>
    /// <param name="service">The service name.</param>
    /// <param name="account">The account name.</param>
    /// <returns>The command line without the trailing line break.</returns>
    public static string FindGenericPassword(string service, string account) =>
        "find-generic-password -s " + Quote(service) + " -a " + Quote(account) + " -w";

    /// <summary>The command that deletes a generic password.</summary>
    /// <param name="service">The service name.</param>
    /// <param name="account">The account name.</param>
    /// <returns>The command line without the trailing line break.</returns>
    public static string DeleteGenericPassword(string service, string account) =>
        "delete-generic-password -s " + Quote(service) + " -a " + Quote(account);
}
