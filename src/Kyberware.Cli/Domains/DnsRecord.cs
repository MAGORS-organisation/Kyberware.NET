using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Domains;

/// <summary>
/// The DNS TXT record that proves the ownership of a domain, as the CLI shows it: only when the
/// server sent it in the Kyberware form, <c>_kyberware-verify.&lt;host&gt;</c> with the value
/// <c>kyberware-verify=</c> and 32 base64url characters. Serialized as <c>{"name","type","value"}</c>.
/// </summary>
/// <remarks>
/// A record in any other form is never shown: a CLI that relays any TXT record could be made to ask
/// for, say, an <c>_acme-challenge</c> record that hands a certificate for the domain to someone else.
/// </remarks>
/// <param name="Name">The record name, <c>_kyberware-verify.&lt;host&gt;</c>.</param>
/// <param name="Type">The record type, always <see cref="TxtType"/>.</param>
/// <param name="Value">The record value, <c>kyberware-verify=</c> and 32 base64url characters.</param>
internal sealed record DnsRecord(string Name, string Type, string Value)
{
    /// <summary>The type of the record.</summary>
    public const string TxtType = "TXT";

    /// <summary>What the name of the record starts with; the host follows.</summary>
    public const string NamePrefix = "_kyberware-verify.";

    /// <summary>What the value of the record starts with; the token follows.</summary>
    public const string ValuePrefix = "kyberware-verify=";

    /// <summary>The message of <see cref="Untrusted"/>.</summary>
    public const string UntrustedMessage =
        "The server sent a DNS ownership record that is not in the Kyberware form, so it is not shown.";

    /// <summary>The hint of <see cref="Untrusted"/>.</summary>
    public const string UntrustedHint =
        "Do not publish DNS records the CLI did not show; check with `kyberware whoami` that this is your server.";

    /// <summary>The length of the token after <see cref="ValuePrefix"/>.</summary>
    private const int TokenLength = 32;

    /// <summary>The record a domain waits for.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns>
    /// The record when the ownership is <see cref="OwnershipState.Pending"/> and the server sent it in
    /// the Kyberware form; else <see langword="null"/>.
    /// </returns>
    public static DnsRecord? For(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        return DomainState.Ownership(domain) == OwnershipState.Pending
            ? Read(domain.Host, domain.OwnershipTxtHost, domain.OwnershipTxtValue)
            : null;
    }

    /// <summary>The record that the server sent for a host.</summary>
    /// <param name="host">The host the record belongs to.</param>
    /// <param name="sentName">The record name as sent, or <see langword="null"/>.</param>
    /// <param name="sentValue">The record value as sent, or <see langword="null"/>.</param>
    /// <returns>The record, or <see langword="null"/> when it is not in the Kyberware form for this host.</returns>
    public static DnsRecord? Read(string host, string? sentName, string? sentValue)
    {
        ArgumentNullException.ThrowIfNull(host);

        string name = NamePrefix + host;
        return sentValue is not null
            && string.Equals(sentName, name, StringComparison.OrdinalIgnoreCase)
            && IsKyberwareValue(sentValue)
                ? new DnsRecord(name, TxtType, sentValue)
                : null;
    }

    /// <summary>Whether a domain waits for a DNS record that the server did not send in the Kyberware form.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns>
    /// <see langword="true"/> when the ownership is <see cref="OwnershipState.Pending"/> and
    /// <see cref="For"/> answers <see langword="null"/>.
    /// </returns>
    public static bool IsUntrusted(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        return DomainState.Ownership(domain) == OwnershipState.Pending && For(domain) is null;
    }

    /// <summary>
    /// The failure for a record not in the Kyberware form: <see cref="UntrustedMessage"/> with
    /// <see cref="UntrustedHint"/>.
    /// </summary>
    /// <returns>The exception, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    public static CliException Untrusted() => new(UntrustedMessage, ExitCodes.ServerError, UntrustedHint);

    /// <summary>The rows of the record for <c>IOutputWriter.WriteCopyable</c>.</summary>
    /// <returns><c>Name</c>, <c>Type</c> and <c>Value</c>.</returns>
    public IReadOnlyList<(string Label, string Value)> Rows() => [("Name", Name), ("Type", Type), ("Value", Value)];

    /// <summary>Whether a value is <c>kyberware-verify=</c> followed by exactly 32 base64url characters.</summary>
    /// <param name="value">The value the server sent.</param>
    /// <returns><see langword="true"/> for a value in the Kyberware form.</returns>
    private static bool IsKyberwareValue(string value)
    {
        if (!value.StartsWith(ValuePrefix, StringComparison.Ordinal) || value.Length != ValuePrefix.Length + TokenLength)
        {
            return false;
        }

        for (int i = ValuePrefix.Length; i < value.Length; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
            {
                return false;
            }
        }

        return true;
    }
}
