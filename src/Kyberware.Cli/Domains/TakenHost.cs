using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Domains;

/// <summary>
/// The 409 <c>domain-taken</c> answer for a host of another workspace: the DNS TXT record that proves the ownership
/// for the workspace of the caller, when the server names it, and the refusal that says what to do with it.
/// </summary>
internal static class TakenHost
{
    /// <summary>The extension member with the name of the record.</summary>
    private const string TxtHostMember = "ownership_txt_host";

    /// <summary>The extension member with the value of the record.</summary>
    private const string TxtValueMember = "ownership_txt_value";

    /// <summary>The record that decides who gets the host.</summary>
    /// <param name="exception">The refusal of <c>POST /api/v1/domains</c>.</param>
    /// <param name="host">The host as the server stores it.</param>
    /// <returns>
    /// The record; <see langword="null"/> when the host is not taken, when the server names no record (it asks for no
    /// proof, or it found the proof already), or when the record is not in the Kyberware form for this host.
    /// </returns>
    public static DnsRecord? Record(KyberwareApiException exception, string host)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(host);

        return exception.Problem is { Type: ProblemCodes.DomainTaken } problem
            ? DnsRecord.Read(host, problem.GetExtensionString(TxtHostMember), problem.GetExtensionString(TxtValueMember))
            : null;
    }

    /// <summary>The refusal with a hint that names the record: the usual message and exit code of a taken host.</summary>
    /// <param name="exception">The refusal of <c>POST /api/v1/domains</c>.</param>
    /// <param name="host">The host as the server stores it.</param>
    /// <param name="record">The record (<see cref="Record"/>).</param>
    /// <param name="again">What to do after the record is published, for example <c>enter the host again</c>.</param>
    /// <param name="recordShown">
    /// Whether the record stands above the refusal; else the hint has its name and its value.
    /// </param>
    /// <returns>The failure, with the answer as the inner exception.</returns>
    public static CliException Refusal(
        KyberwareApiException exception,
        string host,
        DnsRecord record,
        string again,
        bool recordShown)
    {
        ArgumentNullException.ThrowIfNull(record);

        string publish = recordShown
            ? "publish the DNS record above"
            : "publish the TXT record " + record.Name + " with the value " + record.Value;
        return ProblemTranslator.WithHint(
            exception,
            "If you own " + host + ", " + publish + " at your DNS provider, then " + again + ". DNS changes can take minutes, sometimes"
                + " hours, and a check made before the record existed can be remembered for up to an hour. If you do not own it, use a"
                + " different host name.");
    }
}
