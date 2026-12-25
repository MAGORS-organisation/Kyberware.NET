using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// JSON answers of the workspace API for the fake server (part 6): domains with their ownership and
/// check states, verification answers and history rows, apps, SDK keys, API keys, webhooks, webhook
/// deliveries and abuse reports, each as a <see cref="JsonObject"/> a test can change before it is
/// serialized, plus the paths and constants the tests share.
/// </summary>
/// <remarks>
/// Built on <see cref="LinkFixtures"/>: the same tenant, ids and hosts (<see cref="Host"/> is
/// <c>go.example.com</c>, the default domain; <see cref="IosAppId"/> is the iOS app of the link
/// tests). The fixed clock of <see cref="CliHarness"/> stands at 2026-12-01T12:00:00Z; the times here
/// lie before it unless a name says otherwise.
/// </remarks>
internal static class WorkspaceFixtures
{
    // ---------------------------------------------------------------------------------------------
    // Ids, hosts and values
    // ---------------------------------------------------------------------------------------------

    public const string TenantId = LinkFixtures.TenantId;

    /// <summary>The default domain, <c>go.example.com</c>.</summary>
    public const string Host = LinkFixtures.LinkHost;

    /// <summary>A second domain, <c>links.example.org</c>.</summary>
    public const string OtherHost = LinkFixtures.OtherHost;

    public const string DomainId = LinkFixtures.DomainId;

    public const string OtherDomainId = LinkFixtures.OtherDomainId;

    /// <summary>The iOS app, the app of the link tests.</summary>
    public const string IosAppId = LinkFixtures.AppId;

    public const string AndroidAppId = LinkFixtures.AndroidAppId;

    /// <summary>The app whose bundle id holds shell syntax and a right-to-left override (<see cref="InjectionBundle"/>).</summary>
    public const string InjectionAppId = "0193a7c2-0000-7000-8000-00000000a003";

    /// <summary>A further app id, for example a second app of one platform.</summary>
    public const string OtherAppId = "0193a7c2-0000-7000-8000-00000000a004";

    public const string Bundle = "com.example.shop";

    /// <summary>A bundle id the server stores although no grammar allows it: <c>;</c>, <c>$( )</c>, a space and U+202E.</summary>
    public const string InjectionBundle = "com.example;$(id) \u202Eshop";

    /// <summary><see cref="InjectionBundle"/> as <c>TerminalText.Reveal</c> shows it: U+202E becomes U+FFFD.</summary>
    public const string InjectionBundleRevealed = "com.example;$(id) \uFFFDshop";

    public const string TeamId = "ABCDE12345";

    /// <summary>A numeric App Store id.</summary>
    public const string StoreId = "123456789";

    /// <summary>The App Store page of <see cref="StoreId"/>.</summary>
    public const string AppStoreUrl = "https://apps.apple.com/app/id123456789";

    /// <summary>The Google Play page of <see cref="Bundle"/>.</summary>
    public const string PlayStoreUrl = "https://play.google.com/store/apps/details?id=com.example.shop";

    /// <summary>A SHA-256 fingerprint in the stored form (95 characters).</summary>
    public const string Fingerprint =
        "14:6D:E9:83:C5:73:06:50:D8:EE:B9:95:2F:34:FC:64:16:A0:83:42:E6:1D:BE:A8:8A:04:96:B2:3F:CF:44:E5";

    /// <summary><see cref="Fingerprint"/> as a user may type it: 64 lower-case digits without colons.</summary>
    public const string FingerprintHex = "146de983c5730650d8eeb9952f34fc6416a08342e61dbea88a0496b23fcf44e5";

    /// <summary>A second fingerprint in the stored form.</summary>
    public const string OtherFingerprint =
        "FA:C6:17:45:DC:09:03:78:6F:B9:ED:E6:2A:96:2B:39:9F:73:48:F0:BB:6F:89:9B:83:32:66:75:91:03:3B:9C";

    /// <summary>The name of the DNS ownership record of <see cref="Host"/>.</summary>
    public const string TxtHost = "_kyberware-verify." + Host;

    /// <summary>A DNS ownership record value in the Kyberware form: <c>kyberware-verify=</c> and 32 base64url characters.</summary>
    public const string TxtValue = "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh";

    /// <summary>The name of a TXT record that is not a Kyberware ownership record.</summary>
    public const string UntrustedTxtHost = "_acme-challenge." + Host;

    /// <summary>A TXT value that is not in the Kyberware form.</summary>
    public const string UntrustedTxtValue = "acme-validation-token-0123456789";

    /// <summary>When <see cref="Host"/> was last checked, in the default fixtures.</summary>
    public const string LastCheckedAt = "2026-11-30T09:00:00+00:00";

    /// <summary>When the DNS ownership of a verified domain was proved.</summary>
    public const string OwnershipVerifiedAt = "2026-11-02T08:00:00+00:00";

    /// <summary>When the checks of a verification answer ran.</summary>
    public const string CheckedAt = "2026-12-01T11:59:00+00:00";

    /// <summary>The server's propagation notice after a verification run (its default of 7 days).</summary>
    public const string PropagationNotice =
        "Association file changes reach devices only as their cached copy expires, which takes up to 7 days on both platforms."
        + " A device that already visited this host may keep the old file until then.";

    /// <summary>The server's warning for an Android app without any fingerprint.</summary>
    public const string NoFingerprintWarning =
        "No signing certificate fingerprint is registered, so the Digital Asset Links file for this application cannot be"
        + " generated and Android app links will not verify.";

    /// <summary>The server's warning for a fingerprint missing from the declared Play signing fingerprints.</summary>
    public const string UploadKeyWarning =
        "The registered fingerprint does not match any fingerprint you have declared as coming from Play App Signing. If this is"
        + " the upload certificate from your local keystore, app links will verify in a debug build and silently fail for every"
        + " install from the Play Store. Copy the SHA-256 from Play Console under Setup, App signing, App signing key"
        + " certificate, and record it as a Play signing fingerprint.";

    public const string SdkKeyId = "0193a7c2-0000-7000-8000-00000000e001";

    public const string SdkPrefix = "SdKy1234";

    /// <summary>The secret part of <see cref="SdkSecret"/> (43 characters).</summary>
    public const string SdkSecretPart = "sDkSeCrEt0123456789sDkSeCrEt0123456789sDkSe";

    /// <summary>The secret of a created SDK key; it may appear only once, in stdout or the document.</summary>
    public const string SdkSecret = "kybsdk_" + SdkPrefix + "_" + SdkSecretPart;

    /// <summary>A second SDK key, revoked in <see cref="RevokedSdkKeyObject"/>.</summary>
    public const string OtherSdkKeyId = "0193a7c2-0000-7000-8000-00000000e002";

    public const string OtherSdkPrefix = "SdKy5678";

    /// <summary>The API key the harness signs in with (<see cref="CliHarness.ApiKey"/>), as the key list holds it.</summary>
    public const string InUseKeyId = "0193a7c2-0000-7000-8000-00000000f001";

    public const string InUseKeyName = "laptop";

    /// <summary>The expiry of the key in use.</summary>
    public const string InUseKeyExpiresAt = "2027-03-01T12:00:00+00:00";

    public const string BootstrapKeyId = "0193a7c2-0000-7000-8000-00000000f002";

    public const string BootstrapPrefix = "RoOt0001";

    /// <summary>An owner key limited to link scopes, so it cannot manage API keys.</summary>
    public const string ScopedOwnerKeyId = "0193a7c2-0000-7000-8000-00000000f003";

    public const string ScopedOwnerPrefix = "ScOp0001";

    public const string ScopedOwnerName = "ci-owner";

    public const string EditorKeyId = "0193a7c2-0000-7000-8000-00000000f004";

    public const string EditorPrefix = "EdIt0001";

    public const string EditorKeyName = "ci-links";

    public const string RevokedKeyId = "0193a7c2-0000-7000-8000-00000000f005";

    public const string RevokedPrefix = "ReVo0001";

    public const string ExpiredKeyId = "0193a7c2-0000-7000-8000-00000000f006";

    public const string ExpiredPrefix = "ExPi0001";

    /// <summary>The id of the API key <c>keys create</c> creates.</summary>
    public const string NewKeyId = "0193a7c2-0000-7000-8000-00000000f010";

    public const string NewKeyPrefix = "NeWk1234";

    /// <summary>The secret part of <see cref="NewKeySecret"/> (43 characters).</summary>
    public const string NewKeySecretPart = "nEwKeY0123456789nEwKeY0123456789nEwKeY01234";

    /// <summary>The secret of a created API key; it may appear only once, in stdout or the document.</summary>
    public const string NewKeySecret = "kyberware_" + NewKeyPrefix + "_" + NewKeySecretPart;

    public const string WebhookId = "0193a7c2-0000-7000-8000-00000000b001";

    public const string OtherWebhookId = "0193a7c2-0000-7000-8000-00000000b002";

    public const string WebhookUrl = "https://hooks.example.com/kyberware";

    // ---------------------------------------------------------------------------------------------
    // Paths
    // ---------------------------------------------------------------------------------------------

    public const string TenantPath = "/api/v1/tenants/me";

    public const string DomainsPath = "/api/v1/domains";

    public const string AppsPath = "/api/v1/apps";

    public const string ApiKeysPath = "/api/v1/api-keys";

    public const string LinksPath = "/api/v1/links";

    public const string WebhooksPath = "/api/v1/webhooks";

    public const string DeliveriesPath = "/api/v1/webhooks/deliveries";

    public const string AbuseReportsPath = "/api/v1/abuse-reports";

    public static string DomainPath(string id = DomainId) => DomainsPath + "/" + id;

    public static string VerifyOwnershipPath(string id = DomainId) => DomainPath(id) + "/verify-ownership";

    public static string VerifyPath(string id = DomainId) => DomainPath(id) + "/verify";

    public static string VerificationsPath(string id = DomainId) => DomainPath(id) + "/verifications";

    public static string AppPath(string id = IosAppId) => AppsPath + "/" + id;

    public static string SdkKeysPath(string appId = IosAppId) => AppPath(appId) + "/sdk-keys";

    public static string SdkKeyPath(string appId = IosAppId, string keyId = SdkKeyId) => SdkKeysPath(appId) + "/" + keyId;

    public static string ApiKeyPath(string id) => ApiKeysPath + "/" + id;

    // ---------------------------------------------------------------------------------------------
    // Domains
    // ---------------------------------------------------------------------------------------------

    /// <summary>The name of the DNS ownership record of a host.</summary>
    public static string TxtHostFor(string host) => "_kyberware-verify." + host;

    /// <summary>
    /// A domain on a server that does not require DNS ownership (no TXT members): by default active,
    /// default, every check <c>ok</c> and last checked at <see cref="LastCheckedAt"/>.
    /// </summary>
    public static JsonObject DomainObject(
        string host = Host,
        string id = DomainId,
        bool isDefault = true,
        bool isActive = true,
        string tls = "ok",
        string aasa = "ok",
        string assetlinks = "ok",
        string? lastVerifiedAt = LastCheckedAt,
        string? consentMode = null)
    {
        JsonObject domain = LinkFixtures.DomainObject(host, id, isDefault, isActive);
        domain["tls_status"] = tls;
        domain["aasa_status"] = aasa;
        domain["assetlinks_status"] = assetlinks;
        if (lastVerifiedAt is not null)
        {
            domain["last_verified_at"] = lastVerifiedAt;
        }

        if (consentMode is not null)
        {
            domain["consent_mode_override"] = consentMode;
        }

        return domain;
    }

    /// <summary>A domain that was never checked: every status <c>pending</c>, no <c>last_verified_at</c>.</summary>
    public static JsonObject UncheckedDomainObject(string host = Host, string id = DomainId, bool isDefault = true, bool isActive = true) =>
        DomainObject(host, id, isDefault, isActive, "pending", "pending", "pending", lastVerifiedAt: null);

    /// <summary>A domain switched off on a server that does not require DNS ownership.</summary>
    public static JsonObject SwitchedOffDomainObject(string host = Host, string id = DomainId, bool isDefault = true) =>
        DomainObject(host, id, isDefault, isActive: false);

    /// <summary>
    /// A domain whose DNS ownership is pending: the TXT members in the Kyberware form, no
    /// <c>ownership_verified_at</c>, never checked. Inactive by default (waiting for DNS); with
    /// <paramref name="isActive"/> a domain created before the server required ownership.
    /// </summary>
    public static JsonObject PendingDomainObject(string host = Host, string id = DomainId, bool isDefault = true, bool isActive = false)
    {
        JsonObject domain = UncheckedDomainObject(host, id, isDefault, isActive);
        domain["ownership_txt_host"] = TxtHostFor(host);
        domain["ownership_txt_value"] = TxtValue;
        return domain;
    }

    /// <summary>A domain whose DNS ownership was proved: the TXT members, <c>ownership_verified_at</c>, active.</summary>
    public static JsonObject VerifiedDomainObject(string host = Host, string id = DomainId, bool isDefault = true, bool isActive = true)
    {
        JsonObject domain = DomainObject(host, id, isDefault, isActive);
        domain["ownership_verified_at"] = OwnershipVerifiedAt;
        domain["ownership_txt_host"] = TxtHostFor(host);
        domain["ownership_txt_value"] = TxtValue;
        return domain;
    }

    /// <summary>
    /// A domain whose DNS ownership is pending with a TXT record that is not in the Kyberware form
    /// (<see cref="UntrustedTxtHost"/>, <see cref="UntrustedTxtValue"/>); inactive by default.
    /// </summary>
    public static JsonObject UntrustedDomainObject(string host = Host, string id = DomainId, bool isDefault = true, bool isActive = false)
    {
        JsonObject domain = UncheckedDomainObject(host, id, isDefault, isActive);
        domain["ownership_txt_host"] = "_acme-challenge." + host;
        domain["ownership_txt_value"] = UntrustedTxtValue;
        return domain;
    }

    /// <summary>The answer of <c>GET /api/v1/domains</c>.</summary>
    public static string Domains(params JsonObject[] domains) => LinkFixtures.Domains(domains);

    /// <summary>
    /// The 409 of <c>POST /api/v1/domains</c> for a host of another workspace, with the DNS record that proves the
    /// ownership of <see cref="Host"/> for the caller.
    /// </summary>
    public static HttpResponseMessage TakenHostResponse(
        string type = "domain-taken",
        string txtHost = TxtHost,
        string? txtValue = TxtValue)
    {
        JsonObject problem = new()
        {
            ["type"] = ProblemCodes.Base + type,
            ["title"] = "The host is already registered.",
            ["status"] = 409,
            ["detail"] = "If you own the host, publish a DNS TXT record at " + txtHost + " with value '" + txtValue + "'.",
            ["ownership_txt_host"] = txtHost,
            ["trace_id"] = "00-trace",
        };
        if (txtValue is not null)
        {
            problem["ownership_txt_value"] = txtValue;
        }

        return CliHarness.JsonResponse(HttpStatusCode.Conflict, problem.ToJsonString(), "application/problem+json");
    }

    // ---------------------------------------------------------------------------------------------
    // Verification
    // ---------------------------------------------------------------------------------------------

    /// <summary>One check of a verification answer.</summary>
    public static JsonObject CheckObject(string kind, string status = "ok", string? detail = null, params string[] codes)
    {
        JsonObject check = new()
        {
            ["kind"] = kind,
            ["status"] = status,
            ["codes"] = JsonStrings(codes),
        };
        if (detail is not null)
        {
            check["detail"] = detail;
        }

        return check;
    }

    /// <summary>
    /// An answer of <c>POST /api/v1/domains/{id}/verify</c> or <c>…/verify-ownership</c>; <c>ok</c> is
    /// true unless a check <c>failed</c>. The propagation notice is set unless <paramref name="notice"/> is false.
    /// </summary>
    public static JsonObject VerificationObject(
        IEnumerable<JsonObject> checks,
        string host = Host,
        string id = DomainId,
        string checkedAt = CheckedAt,
        bool notice = true)
    {
        JsonObject[] all = checks.ToArray();
        bool ok = !all.Any(check => string.Equals(check["status"]?.GetValue<string>(), "failed", StringComparison.Ordinal));
        JsonObject response = new()
        {
            ["domain_id"] = id,
            ["host"] = host,
            ["ok"] = ok,
            ["checked_at"] = checkedAt,
            ["checks"] = new JsonArray(all.Select(check => (JsonNode?)check).ToArray()),
        };
        if (notice)
        {
            response["propagation_notice"] = PropagationNotice;
        }

        return response;
    }

    /// <summary>Every association check <c>ok</c>, in the server's order: dns, tls, aasa, assetlinks.</summary>
    public static JsonObject AllOkVerification(string host = Host, string id = DomainId) =>
        VerificationObject(
            [
                CheckObject("dns", "ok", "The host resolves to a public address."),
                CheckObject("tls", "ok", "The host answered over HTTPS with a certificate this engine trusts."),
                CheckObject("aasa", "ok", "The association file is present, well formed and lists the expected identifiers."),
                CheckObject("assetlinks", "ok", "The association file is present, well formed and lists the expected identifiers."),
            ],
            host,
            id);

    /// <summary>The Apple file check <c>failed</c> with <c>well_known.status</c>; the others <c>ok</c>.</summary>
    public static JsonObject FailedVerification(string host = Host, string id = DomainId, params string[] codes) =>
        VerificationObject(
            [
                CheckObject("dns", "ok", "The host resolves to a public address."),
                CheckObject("tls", "ok", "The host answered over HTTPS with a certificate this engine trusts."),
                CheckObject(
                    "aasa",
                    "failed",
                    "The association file answered with HTTP status 404.",
                    codes.Length > 0 ? codes : ["well_known.status"]),
                CheckObject("assetlinks", "ok", "The association file is present, well formed and lists the expected identifiers."),
            ],
            host,
            id);

    /// <summary>The Android file check with a tolerated <c>warning</c> (<c>well_known.upload_certificate</c>); <c>ok</c> true.</summary>
    public static JsonObject WarningVerification(string host = Host, string id = DomainId) =>
        VerificationObject(
            [
                CheckObject("dns", "ok", "The host resolves to a public address."),
                CheckObject("tls", "ok", "The host answered over HTTPS with a certificate this engine trusts."),
                CheckObject("aasa", "ok", "The association file is present, well formed and lists the expected identifiers."),
                CheckObject(
                    "assetlinks",
                    "warning",
                    "The fingerprint looks like an upload certificate.",
                    "well_known.upload_certificate"),
            ],
            host,
            id);

    /// <summary>An answer of <c>POST /api/v1/domains/{id}/verify-ownership</c>: the record found or not.</summary>
    public static JsonObject OwnershipVerification(bool verified, string host = Host, string id = DomainId) =>
        VerificationObject(
            [
                verified
                    ? CheckObject("ownership", "ok", "DNS TXT record verified at " + TxtHostFor(host) + ".")
                    : CheckObject(
                        "ownership",
                        "failed",
                        "Expected TXT record at " + TxtHostFor(host) + " with value '" + TxtValue + "'.",
                        "dns.txt_mismatch"),
            ],
            host,
            id,
            notice: false);

    /// <summary>One row of <c>GET /api/v1/domains/{id}/verifications</c>.</summary>
    public static JsonObject RecordObject(string kind, string status, string checkedAt, int? httpStatus = null, int redirectCount = 0)
    {
        JsonObject record = new()
        {
            ["kind"] = kind,
            ["status"] = status,
            ["redirect_count"] = redirectCount,
            ["checked_at"] = checkedAt,
        };
        if (httpStatus is int code)
        {
            record["http_status"] = code;
        }

        return record;
    }

    /// <summary>The four rows of one verification run (dns, tls, aasa, assetlinks), sharing <paramref name="checkedAt"/>.</summary>
    public static JsonObject[] RunRecords(
        string checkedAt,
        string dns = "ok",
        string tls = "ok",
        string aasa = "ok",
        string assetlinks = "ok") =>
        [
            RecordObject("dns", dns, checkedAt),
            RecordObject("tls", tls, checkedAt),
            RecordObject("aasa", aasa, checkedAt, aasa == "ok" ? 200 : 404),
            RecordObject("assetlinks", assetlinks, checkedAt, assetlinks == "ok" ? 200 : 404),
        ];

    /// <summary>The answer of <c>GET /api/v1/domains/{id}/verifications</c>, newest first as given.</summary>
    public static string Verifications(params JsonObject[] records) => Page(records);

    // ---------------------------------------------------------------------------------------------
    // Apps
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// An iOS app: <see cref="Bundle"/>, team id <see cref="TeamId"/>, store id <see cref="StoreId"/>,
    /// paired with <see cref="DomainId"/> unless <paramref name="domainIds"/> says otherwise (empty: none).
    /// </summary>
    public static JsonObject IosAppObject(
        string bundle = Bundle,
        string id = IosAppId,
        string? teamId = TeamId,
        string? storeId = StoreId,
        string? storeUrl = null,
        string[]? domainIds = null,
        string? appClip = null,
        string? customScheme = null)
    {
        JsonObject app = LinkFixtures.AppObject("ios", bundle, id, storeUrl, storeId);
        if (teamId is not null)
        {
            app["team_id"] = teamId;
        }

        if (appClip is not null)
        {
            app["app_clip_bundle_id"] = appClip;
        }

        if (customScheme is not null)
        {
            app["custom_scheme"] = customScheme;
        }

        app["domain_ids"] = JsonStrings(domainIds ?? [DomainId]);
        return app;
    }

    /// <summary>
    /// An Android app: <see cref="Bundle"/> with <see cref="Fingerprint"/> unless
    /// <paramref name="fingerprints"/> says otherwise, paired with <see cref="DomainId"/> unless
    /// <paramref name="domainIds"/> says otherwise, and the server's <paramref name="warnings"/>.
    /// </summary>
    public static JsonObject AndroidAppObject(
        string bundle = Bundle,
        string id = AndroidAppId,
        string[]? fingerprints = null,
        string[]? domainIds = null,
        string[]? warnings = null,
        string? storeUrl = null)
    {
        JsonObject app = LinkFixtures.AppObject("android", bundle, id, storeUrl, storeId: null);
        app["cert_fingerprints"] = JsonStrings(fingerprints ?? [Fingerprint]);
        app["domain_ids"] = JsonStrings(domainIds ?? [DomainId]);
        app["warnings"] = JsonStrings(warnings ?? []);
        return app;
    }

    /// <summary>An app whose bundle id is <see cref="InjectionBundle"/>, with the id <see cref="InjectionAppId"/>.</summary>
    public static JsonObject InjectionAppObject(string platform = "ios", string[]? domainIds = null) =>
        string.Equals(platform, "android", StringComparison.Ordinal)
            ? AndroidAppObject(InjectionBundle, InjectionAppId, domainIds: domainIds)
            : IosAppObject(InjectionBundle, InjectionAppId, domainIds: domainIds);

    /// <summary>The answer of <c>GET /api/v1/apps</c>.</summary>
    public static string Apps(params JsonObject[] apps) => LinkFixtures.Apps(apps);

    /// <summary>A key of an app: active by default.</summary>
    public static JsonObject SdkKeyObject(
        string id = SdkKeyId,
        string prefix = SdkPrefix,
        bool isActive = true,
        string appId = IosAppId,
        string createdAt = "2026-11-25T10:00:00+00:00") =>
        new()
        {
            ["id"] = id,
            ["app_id"] = appId,
            ["prefix"] = prefix,
            ["is_active"] = isActive,
            ["created_at"] = createdAt,
        };

    /// <summary>The revoked SDK key <see cref="OtherSdkKeyId"/>, older than <see cref="SdkKeyObject"/>.</summary>
    public static JsonObject RevokedSdkKeyObject(string appId = IosAppId) =>
        SdkKeyObject(OtherSdkKeyId, OtherSdkPrefix, isActive: false, appId, "2026-11-10T10:00:00+00:00");

    /// <summary>The answer of <c>GET /api/v1/apps/{id}/sdk-keys</c>, newest first as given.</summary>
    public static string SdkKeys(params JsonObject[] keys) => Page(keys);

    /// <summary>The answer of <c>POST /api/v1/apps/{id}/sdk-keys</c>: <see cref="SdkSecret"/> with <see cref="SdkPrefix"/>.</summary>
    public static JsonObject SdkKeyCreatedObject(string appId = IosAppId, string id = SdkKeyId) =>
        new()
        {
            ["id"] = id,
            ["app_id"] = appId,
            ["secret"] = SdkSecret,
            ["prefix"] = SdkPrefix,
            ["created_at"] = "2026-12-01T12:00:00+00:00",
        };

    // ---------------------------------------------------------------------------------------------
    // API keys
    // ---------------------------------------------------------------------------------------------

    /// <summary>An API key as <c>GET /api/v1/api-keys</c> lists it.</summary>
    public static JsonObject ApiKeyObject(
        string name,
        string prefix,
        string role = "owner",
        string id = InUseKeyId,
        string[]? scopes = null,
        string? expiresAt = null,
        string? revokedAt = null,
        string? lastUsedAt = null,
        string createdAt = "2026-11-01T10:00:00+00:00")
    {
        JsonObject key = new()
        {
            ["id"] = id,
            ["name"] = name,
            ["prefix"] = prefix,
            ["role"] = role,
            ["scopes"] = JsonStrings(scopes ?? []),
            ["created_at"] = createdAt,
        };
        if (lastUsedAt is not null)
        {
            key["last_used_at"] = lastUsedAt;
        }

        if (expiresAt is not null)
        {
            key["expires_at"] = expiresAt;
        }

        if (revokedAt is not null)
        {
            key["revoked_at"] = revokedAt;
        }

        return key;
    }

    /// <summary>
    /// The key the harness sends (prefix <see cref="CliHarness.KeyPrefix"/>): <see cref="InUseKeyName"/>,
    /// an owner key without scopes that expires at <see cref="InUseKeyExpiresAt"/> unless told otherwise.
    /// </summary>
    public static JsonObject InUseKeyObject(string role = "owner", string? expiresAt = InUseKeyExpiresAt, string[]? scopes = null) =>
        ApiKeyObject(
            InUseKeyName,
            CliHarness.KeyPrefix,
            role,
            InUseKeyId,
            scopes,
            expiresAt,
            lastUsedAt: "2026-12-01T11:00:00+00:00",
            createdAt: "2026-11-20T10:00:00+00:00");

    /// <summary>The bootstrap key: <c>root-bootstrap</c>, owner, no scopes, no expiry.</summary>
    public static JsonObject BootstrapKeyObject(string? expiresAt = null, string? revokedAt = null) =>
        ApiKeyObject(
            "root-bootstrap",
            BootstrapPrefix,
            "owner",
            BootstrapKeyId,
            expiresAt: expiresAt,
            revokedAt: revokedAt,
            lastUsedAt: "2026-11-30T08:00:00+00:00",
            createdAt: "2026-11-01T09:00:00+00:00");

    /// <summary>An owner key limited to <c>links:read</c> and <c>links:write</c>: it cannot manage API keys.</summary>
    public static JsonObject ScopedOwnerKeyObject(string? expiresAt = null) =>
        ApiKeyObject(
            ScopedOwnerName,
            ScopedOwnerPrefix,
            "owner",
            ScopedOwnerKeyId,
            ["links:read", "links:write"],
            expiresAt,
            createdAt: "2026-11-15T10:00:00+00:00");

    /// <summary>An editor key limited to <c>links:read</c> and <c>links:write</c>, expiring 2027-02-28.</summary>
    public static JsonObject EditorKeyObject() =>
        ApiKeyObject(
            EditorKeyName,
            EditorPrefix,
            "editor",
            EditorKeyId,
            ["links:read", "links:write"],
            "2027-02-28T10:00:00+00:00",
            createdAt: "2026-11-25T10:00:00+00:00");

    /// <summary>A revoked viewer key named <c>old-laptop</c>.</summary>
    public static JsonObject RevokedKeyObject() =>
        ApiKeyObject(
            "old-laptop",
            RevokedPrefix,
            "viewer",
            RevokedKeyId,
            revokedAt: "2026-11-28T10:00:00+00:00",
            createdAt: "2026-11-05T10:00:00+00:00");

    /// <summary>A viewer key named <c>dashboard</c> that expired on 2026-11-30.</summary>
    public static JsonObject ExpiredKeyObject() =>
        ApiKeyObject(
            "dashboard",
            ExpiredPrefix,
            "viewer",
            ExpiredKeyId,
            expiresAt: "2026-11-30T10:00:00+00:00",
            createdAt: "2026-11-06T10:00:00+00:00");

    /// <summary>The answer of <c>GET /api/v1/api-keys</c>, newest first as given.</summary>
    public static string ApiKeys(params JsonObject[] keys) => Page(keys);

    /// <summary>
    /// The answer of <c>POST /api/v1/api-keys</c>: <see cref="NewKeySecret"/> with <see cref="NewKeyPrefix"/>
    /// (no scopes and no <c>created_at</c>, as the server answers).
    /// </summary>
    public static JsonObject ApiKeyCreatedObject(
        string name = InUseKeyName,
        string role = "owner",
        string? expiresAt = InUseKeyExpiresAt,
        string id = NewKeyId)
    {
        JsonObject created = new()
        {
            ["id"] = id,
            ["name"] = name,
            ["secret"] = NewKeySecret,
            ["prefix"] = NewKeyPrefix,
            ["role"] = role,
        };
        if (expiresAt is not null)
        {
            created["expires_at"] = expiresAt;
        }

        return created;
    }

    /// <summary>
    /// A 409 <c>idempotency-conflict</c> with reason <c>one_time_secret</c>: a retry whose first attempt
    /// created the key. <paramref name="issuedId"/> and <paramref name="issuedPrefix"/> are left out when
    /// <see langword="null"/>.
    /// </summary>
    public static HttpResponseMessage LostSecretResponse(string? issuedId = NewKeyId, string? issuedPrefix = NewKeyPrefix)
    {
        JsonObject problem = new()
        {
            ["type"] = ProblemCodes.IdempotencyConflict,
            ["title"] = "Conflict",
            ["status"] = 409,
            ["detail"] = "The request was already processed and its answer held a secret that is shown only once.",
            ["reason"] = "one_time_secret",
            ["trace_id"] = "00-trace",
        };
        if (issuedId is not null)
        {
            problem["issued_id"] = issuedId;
        }

        if (issuedPrefix is not null)
        {
            problem["issued_prefix"] = issuedPrefix;
        }

        return CliHarness.JsonResponse(HttpStatusCode.Conflict, problem.ToJsonString(), "application/problem+json");
    }

    /// <summary>A framework problem document for a status, as the server writes for 401 and 403.</summary>
    public static HttpResponseMessage StatusResponse(HttpStatusCode status) =>
        CliHarness.JsonResponse(
            status,
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"type":"https://tools.ietf.org/html/rfc9110","title":"{{status}}","status":{{(int)status}},"trace_id":"00-trace"}"""),
            "application/problem+json");

    // ---------------------------------------------------------------------------------------------
    // Webhooks, deliveries and abuse reports (status)
    // ---------------------------------------------------------------------------------------------

    /// <summary>A webhook subscription.</summary>
    public static JsonObject WebhookObject(string id = WebhookId, bool isActive = true, string url = WebhookUrl) =>
        new()
        {
            ["id"] = id,
            ["url"] = url,
            ["event_types"] = JsonStrings("link.created", "attribution.created"),
            ["is_active"] = isActive,
            ["created_at"] = "2026-11-10T10:00:00+00:00",
        };

    /// <summary>The answer of <c>GET /api/v1/webhooks</c>: a plain JSON array.</summary>
    public static string Webhooks(params JsonObject[] webhooks) =>
        new JsonArray(webhooks.Select(webhook => (JsonNode?)webhook).ToArray()).ToJsonString();

    /// <summary>An id of the form <c>0193a7c2-0000-7000-8000-&lt;12 digits&gt;</c>, for numbered fixtures.</summary>
    public static string NumberedId(int number) =>
        "0193a7c2-0000-7000-8000-" + number.ToString("D12", CultureInfo.InvariantCulture);

    /// <summary>
    /// A webhook delivery. <c>delivered</c> by default; <c>dead</c> for one given up; <c>pending</c> with
    /// <paramref name="lastError"/> for one that waits for a retry.
    /// </summary>
    public static JsonObject DeliveryObject(
        int number = 1,
        string subscriptionId = WebhookId,
        string status = "delivered",
        int attempt = 1,
        string? lastError = null,
        int? responseCode = null,
        string createdAt = "2026-12-01T10:00:00+00:00")
    {
        JsonObject delivery = new()
        {
            ["id"] = NumberedId(10000 + number),
            ["subscription_id"] = subscriptionId,
            ["event_type"] = "link.created",
            ["status"] = status,
            ["attempt"] = attempt,
            ["created_at"] = createdAt,
        };
        if (responseCode is int code)
        {
            delivery["response_code"] = code;
        }

        if (lastError is not null)
        {
            delivery["last_error"] = lastError;
        }

        if (string.Equals(status, "pending", StringComparison.Ordinal) && lastError is not null)
        {
            delivery["next_attempt_at"] = "2026-12-01T12:05:00+00:00";
        }

        if (string.Equals(status, "delivered", StringComparison.Ordinal))
        {
            delivery["delivered_at"] = createdAt;
        }

        return delivery;
    }

    /// <summary>A delivery that was given up (<c>dead</c>) after 8 attempts.</summary>
    public static JsonObject DeadDeliveryObject(int number = 1, string subscriptionId = WebhookId) =>
        DeliveryObject(number, subscriptionId, "dead", 8, "The endpoint answered with HTTP status 500.", 500);

    /// <summary>A delivery that failed and waits for a retry (<c>pending</c> with <c>last_error</c>).</summary>
    public static JsonObject RetryingDeliveryObject(int number = 1, string subscriptionId = WebhookId) =>
        DeliveryObject(number, subscriptionId, "pending", 2, "The endpoint did not answer within 10 seconds.");

    /// <summary>The answer of <c>GET /api/v1/webhooks/deliveries</c>: a plain JSON array, newest first as given.</summary>
    public static string Deliveries(params JsonObject[] deliveries) =>
        new JsonArray(deliveries.Select(delivery => (JsonNode?)delivery).ToArray()).ToJsonString();

    /// <summary>An abuse report of the fixture link: <c>new</c> by default.</summary>
    public static JsonObject AbuseReportObject(int number = 1, string status = "new", string reason = "phishing") =>
        new()
        {
            ["id"] = NumberedId(20000 + number),
            ["tenant_id"] = TenantId,
            ["link_id"] = LinkFixtures.LinkId,
            ["reason"] = reason,
            ["status"] = status,
            ["has_reporter_contact"] = false,
            ["created_at"] = "2026-11-30T10:00:00+00:00",
        };

    /// <summary>The answer of <c>GET /api/v1/abuse-reports</c>: a page whose <c>total</c> is the number of items.</summary>
    public static string AbuseReports(params JsonObject[] reports) => Page(reports);

    /// <summary>The answer of <c>GET /api/v1/abuse-reports</c> with <paramref name="count"/> new reports.</summary>
    public static string AbuseReports(int count) =>
        Page(Enumerable.Range(1, count).Select(number => AbuseReportObject(number)));

    // ---------------------------------------------------------------------------------------------
    // Answers and reading
    // ---------------------------------------------------------------------------------------------

    /// <summary>Answers <c>GET /api/v1/domains</c>.</summary>
    public static void AnswerDomains(CliHarness cli, params JsonObject[] domains) =>
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, Domains(domains));

    /// <summary>Answers <c>GET /api/v1/apps</c>.</summary>
    public static void AnswerApps(CliHarness cli, params JsonObject[] apps) =>
        cli.Answer(HttpMethod.Get, AppsPath, HttpStatusCode.OK, Apps(apps));

    /// <summary>Answers <c>GET /api/v1/api-keys</c> (with or without <c>includeRevoked</c>).</summary>
    public static void AnswerApiKeys(CliHarness cli, params JsonObject[] keys) =>
        cli.Answer(HttpMethod.Get, ApiKeysPath, HttpStatusCode.OK, ApiKeys(keys));

    /// <summary>A fixture read the way the CLI reads the server's answer.</summary>
    public static T Read<T>(JsonNode json) => JsonSerializer.Deserialize<T>(json.ToJsonString(), KyberwareJson.Default)!;

    /// <summary>A page document: <c>{"items":[…],"total":n}</c>.</summary>
    public static string Page(IEnumerable<JsonObject> items)
    {
        JsonObject[] all = items.ToArray();
        return new JsonObject
        {
            ["items"] = new JsonArray(all.Select(item => (JsonNode?)item).ToArray()),
            ["total"] = all.Length,
        }.ToJsonString();
    }

    /// <summary>A JSON array of strings.</summary>
    public static JsonArray JsonStrings(params string[] values) => new(values.Select(value => (JsonNode?)value).ToArray());
}
