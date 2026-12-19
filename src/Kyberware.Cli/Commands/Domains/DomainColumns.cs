using System.Globalization;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// The columns of a list of domains: the table of <c>kyberware domains list</c>, and the CSV columns
/// that <c>list</c>, <c>get</c>, <c>add</c> and <c>edit</c> share, so a script reads one shape whichever
/// command wrote it.
/// </summary>
internal static class DomainColumns
{
    /// <summary>What a time column shows for a domain that was never checked.</summary>
    public const string Never = "never";

    /// <summary>The <c>default</c> column's value for a default domain in the table.</summary>
    public const string Yes = "yes";

    /// <summary>
    /// The table columns: <c>Host</c>, <c>Status</c>, <c>Default</c> (<c>yes</c> or <c>-</c>),
    /// <c>HTTPS</c>, <c>Apple file</c>, <c>Android file</c> (the display words of the check statuses)
    /// and <c>Checked</c> (the local time of the last check, or <c>never</c>).
    /// </summary>
    /// <param name="zone">The zone times are shown in.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<DomainResponse>> Table(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("Host", domain => domain.Host),
            new("Status", DomainState.Describe),
            new("Default", domain => domain.IsDefault ? Yes : null),
            new("HTTPS", domain => DomainState.CheckWord(domain.TlsStatus ?? string.Empty)),
            new("Apple file", domain => DomainState.CheckWord(domain.AasaStatus ?? string.Empty)),
            new("Android file", domain => DomainState.CheckWord(domain.AssetlinksStatus ?? string.Empty)),
            new("Checked", domain => CheckedText(domain, zone)),
        ];
    }

    /// <summary>
    /// The CSV columns:
    /// <c>id,host,default,active,ownership,txt_name,txt_value,tls,aasa,assetlinks,last_verified_at,created_at</c>,
    /// with <c>default</c> and <c>active</c> as <c>true</c> or <c>false</c>, <c>ownership</c> as
    /// <c>verified</c>, <c>pending</c> or <c>not_required</c>, the DNS record only when it is in the
    /// Kyberware form (<see cref="DnsRecord.For"/>), the statuses as the server sent them and the times in
    /// ISO 8601.
    /// </summary>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<DomainResponse>> Csv() =>
    [
        new("id", domain => domain.Id.ToString("D", CultureInfo.InvariantCulture)),
        new("host", domain => domain.Host),
        new("default", domain => domain.IsDefault ? "true" : "false"),
        new("active", domain => domain.IsActive ? "true" : "false"),
        new("ownership", OwnershipWord),
        new("txt_name", domain => DnsRecord.For(domain)?.Name),
        new("txt_value", domain => DnsRecord.For(domain)?.Value),
        new("tls", domain => domain.TlsStatus),
        new("aasa", domain => domain.AasaStatus),
        new("assetlinks", domain => domain.AssetlinksStatus),
        new("last_verified_at", domain => domain.LastVerifiedAt is DateTimeOffset checkedAt ? DisplayFormat.Iso(checkedAt) : null),
        new("created_at", domain => DisplayFormat.Iso(domain.CreatedAt)),
    ];

    /// <summary>
    /// Writes one domain as the document of a machine format: the wire object in JSON and YAML, one row
    /// with the <see cref="Csv"/> columns in CSV. Writes nothing in the table format, where the command
    /// shows its own lines.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="domain">The domain.</param>
    public static void WriteDocument(IOutputWriter output, DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(domain);

        switch (output.Format)
        {
            case OutputFormat.Csv:
                output.WriteList<DomainResponse>([domain], Csv());
                break;
            case OutputFormat.Json:
            case OutputFormat.Yaml:
                output.WriteObject(domain);
                break;
            default:
                break;
        }
    }

    /// <summary>The local time of the last check of a domain.</summary>
    /// <param name="domain">The domain.</param>
    /// <param name="zone">The zone the time is shown in.</param>
    /// <returns>The time, or <see cref="Never"/> when the domain was never checked.</returns>
    public static string CheckedText(DomainResponse domain, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(zone);

        return DisplayFormat.Timestamp(domain.LastVerifiedAt, zone) ?? Never;
    }

    /// <summary>The <c>ownership</c> value of the CSV columns.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns><c>verified</c>, <c>pending</c> or <c>not_required</c>.</returns>
    public static string OwnershipWord(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        return DomainState.Ownership(domain) switch
        {
            OwnershipState.Verified => "verified",
            OwnershipState.Pending => "pending",
            _ => "not_required",
        };
    }
}
