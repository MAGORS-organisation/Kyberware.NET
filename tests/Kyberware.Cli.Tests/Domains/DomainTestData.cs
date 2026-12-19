using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Domains;

/// <summary>
/// Domain and verification answers for the tests of the shared domain services, built on
/// <see cref="LinkFixtures"/> (<c>go.example.com</c>, <see cref="LinkFixtures.DomainId"/>).
/// </summary>
internal static class DomainTestData
{
    /// <summary>The DNS ownership record name of <see cref="LinkFixtures.LinkHost"/>.</summary>
    public const string TxtHost = "_kyberware-verify." + LinkFixtures.LinkHost;

    /// <summary>A DNS ownership record value in the Kyberware form (32 base64url characters).</summary>
    public const string TxtValue = "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh";

    /// <summary>The path of the domain with <see cref="LinkFixtures.DomainId"/>.</summary>
    public const string DomainPath = "/api/v1/domains/" + LinkFixtures.DomainId;

    /// <summary>The path of the ownership check of that domain.</summary>
    public const string OwnershipPath = DomainPath + "/verify-ownership";

    /// <summary>The path of the association check of that domain.</summary>
    public const string VerifyPath = DomainPath + "/verify";

    /// <summary>The instant of the checks.</summary>
    public const string CheckedAt = "2026-12-01T11:58:00+00:00";

    /// <summary>A domain waiting for its DNS ownership record: never checked, switched off unless told otherwise.</summary>
    public static JsonObject PendingObject(bool isActive = false, string? txtHost = TxtHost, string? txtValue = TxtValue)
    {
        JsonObject domain = LinkFixtures.DomainObject(isActive: isActive);
        domain["tls_status"] = "pending";
        domain["aasa_status"] = "pending";
        domain["assetlinks_status"] = "pending";
        domain["ownership_txt_host"] = txtHost;
        domain["ownership_txt_value"] = txtValue;
        return domain;
    }

    /// <summary>A domain whose DNS ownership was verified, active.</summary>
    public static JsonObject VerifiedObject()
    {
        JsonObject domain = LinkFixtures.DomainObject();
        domain["ownership_verified_at"] = "2026-11-30T09:15:00+00:00";
        domain["ownership_txt_host"] = TxtHost;
        domain["ownership_txt_value"] = TxtValue;
        return domain;
    }

    /// <summary>The fixture domain changed by <paramref name="change"/>, read the way the client reads it.</summary>
    public static DomainResponse Domain(Action<JsonObject>? change = null)
    {
        JsonObject domain = LinkFixtures.DomainObject();
        change?.Invoke(domain);
        return Read<DomainResponse>(domain);
    }

    /// <summary>A JSON answer read the way the client reads it.</summary>
    public static T Read<T>(JsonNode json) => JsonSerializer.Deserialize<T>(json.ToJsonString(), KyberwareJson.Default)!;

    /// <summary>One check of a verification answer.</summary>
    public static JsonObject Check(string kind, string status, string? detail = null, params string[] codes)
    {
        JsonObject check = new()
        {
            ["kind"] = kind,
            ["status"] = status,
            ["codes"] = new JsonArray(codes.Select(code => (JsonNode?)code).ToArray()),
        };
        if (detail is not null)
        {
            check["detail"] = detail;
        }

        return check;
    }

    /// <summary>A verification answer for the fixture domain; <c>ok</c> unless a check failed.</summary>
    public static JsonObject VerificationObject(string? notice, params JsonObject[] checks) =>
        new()
        {
            ["domain_id"] = LinkFixtures.DomainId,
            ["host"] = LinkFixtures.LinkHost,
            ["ok"] = checks.All(check => (string?)check["status"] != "failed"),
            ["checked_at"] = CheckedAt,
            ["checks"] = new JsonArray(checks.Select(check => (JsonNode?)check).ToArray()),
            ["propagation_notice"] = notice,
        };

    /// <summary>The answer of the ownership check: found or not.</summary>
    public static string Ownership(bool found) =>
        VerificationObject(
            null,
            found
                ? Check("ownership", "ok", "DNS TXT record verified at " + TxtHost + ".")
                : Check("ownership", "failed", "Expected TXT record at " + TxtHost + " with value '" + TxtValue + "'.", "dns.txt_mismatch"))
            .ToJsonString();
}
