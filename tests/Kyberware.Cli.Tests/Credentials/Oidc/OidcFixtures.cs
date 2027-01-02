using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

/// <summary>
/// The identity provider of the single sign-on tests: the server's settings, the discovery document, unsigned tokens,
/// token answers, and profiles signed in with a stored session. Its routes start with <c>/realms/kyberware/</c>, so
/// the harness, which answers by path, tells them from the Kyberware API; the tests check the host separately.
/// </summary>
internal static class OidcFixtures
{
    /// <summary>The host of the identity provider.</summary>
    public const string Host = "login.example.com";

    /// <summary>The issuer, which is the authority the server publishes.</summary>
    public const string Authority = "https://" + Host + "/realms/kyberware";

    /// <summary>The public client of the CLI.</summary>
    public const string ClientId = "kyberware-cli";

    /// <summary>The audience the server expects in a token: its own address.</summary>
    public const string Audience = CliHarness.Server;

    /// <summary>The account the tokens name.</summary>
    public const string Account = "alice@example.com";

    /// <summary>The path of the discovery document.</summary>
    public const string DiscoveryPath = "/realms/kyberware/.well-known/openid-configuration";

    /// <summary>The path of the authorization endpoint.</summary>
    public const string AuthorizationPath = "/realms/kyberware/protocol/openid-connect/auth";

    /// <summary>The path of the token endpoint.</summary>
    public const string TokenPath = "/realms/kyberware/protocol/openid-connect/token";

    /// <summary>The path of the device authorization endpoint.</summary>
    public const string DevicePath = "/realms/kyberware/protocol/openid-connect/auth/device";

    /// <summary>The path of the revocation endpoint.</summary>
    public const string RevocationPath = "/realms/kyberware/protocol/openid-connect/revoke";

    /// <summary>The token endpoint.</summary>
    public const string TokenEndpoint = "https://" + Host + TokenPath;

    /// <summary>The revocation endpoint.</summary>
    public const string RevocationEndpoint = "https://" + Host + RevocationPath;

    /// <summary>A refresh token; printable ASCII and secret.</summary>
    public const string RefreshToken = "rEfReSh-0123456789-abcdefghijklmnopqrstuvwxyz-ABCDEFG";

    /// <summary>The refresh token a renewal hands out when the identity provider rotates it.</summary>
    public const string RotatedRefreshToken = "rOtAtEd-0123456789-abcdefghijklmnopqrstuvwxyz-ABCDEFG";

    /// <summary>The session id of a seeded session.</summary>
    public const string SessionId = "0123456789abcdef";

    /// <summary>The authorization code the fake browser brings back.</summary>
    public const string Code = "cOdE-0123456789-abcdefghijklmnop";

    /// <summary>A JSON answer of the identity provider.</summary>
    public static HttpResponseMessage Json(HttpStatusCode status, string json) => CliHarness.JsonResponse(status, json);

    /// <summary>The single sign-on settings the server publishes at <c>GET /api/v1/auth/config</c>.</summary>
    public static string AuthConfigJson(
        bool enabled = true,
        string? authority = Authority,
        string? clientId = ClientId,
        string? audience = Audience,
        params string[] scopes)
    {
        JsonObject config = new() { ["oidc_enabled"] = enabled };
        if (authority is not null)
        {
            config["authority"] = authority;
        }

        if (clientId is not null)
        {
            config["client_id"] = clientId;
        }

        if (audience is not null)
        {
            config["audience"] = audience;
        }

        config["scopes"] = new JsonArray((scopes.Length == 0 ? new[] { "openid", "profile", "email" } : scopes)
            .Select(scope => (JsonNode?)JsonValue.Create(scope)).ToArray());
        return config.ToJsonString();
    }

    /// <summary>The discovery document, with switches for the members the checks look at.</summary>
    public static JsonObject Discovery(
        string issuer = Authority,
        bool device = true,
        bool revocation = true,
        bool offlineAccess = true,
        string[]? challengeMethods = null,
        bool issParameter = false)
    {
        JsonObject document = new()
        {
            ["issuer"] = issuer,
            ["authorization_endpoint"] = "https://" + Host + AuthorizationPath,
            ["token_endpoint"] = TokenEndpoint,
            ["scopes_supported"] = new JsonArray(
                (offlineAccess ? new[] { "openid", "profile", "email", "offline_access" } : new[] { "openid", "profile", "email" })
                .Select(scope => (JsonNode?)JsonValue.Create(scope)).ToArray()),
            ["code_challenge_methods_supported"] = new JsonArray(
                (challengeMethods ?? new[] { "plain", "S256" }).Select(method => (JsonNode?)JsonValue.Create(method)).ToArray()),
        };
        if (device)
        {
            document["device_authorization_endpoint"] = "https://" + Host + DevicePath;
        }

        if (revocation)
        {
            document["revocation_endpoint"] = RevocationEndpoint;
        }

        if (issParameter)
        {
            document["authorization_response_iss_parameter_supported"] = true;
        }

        return document;
    }

    /// <summary>An unsigned JWT: the header <c>{"alg":"none"}</c>, the claims, and an empty signature.</summary>
    public static string Jwt(JsonObject claims) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes("""{"alg":"none"}""")) + "."
        + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims.ToJsonString())) + ".";

    /// <summary>An access token for the server: its audience, a role claim and a subject.</summary>
    public static string AccessToken(string? role = "owner", string? audience = Audience, long? exp = null, string subject = "access-1")
    {
        JsonObject claims = new() { ["iss"] = Authority, ["sub"] = subject };
        if (audience is not null)
        {
            claims["aud"] = audience;
        }

        if (role is not null)
        {
            claims["kyberware_role"] = role;
        }

        if (exp is long expiry)
        {
            claims["exp"] = expiry;
        }

        return Jwt(claims);
    }

    /// <summary>An ID token of this sign-in: the issuer, the client as audience, the nonce and the account.</summary>
    public static string IdToken(string? nonce, string issuer = Authority, string audience = ClientId, string? email = Account)
    {
        JsonObject claims = new() { ["iss"] = issuer, ["aud"] = audience, ["sub"] = "user-1" };
        if (nonce is not null)
        {
            claims["nonce"] = nonce;
        }

        if (email is not null)
        {
            claims["email"] = email;
        }

        return Jwt(claims);
    }

    /// <summary>A token answer of the token endpoint.</summary>
    public static string TokenAnswer(
        string access,
        string? refresh = RefreshToken,
        string? idToken = null,
        long? expiresIn = 300,
        string? tokenType = "Bearer")
    {
        JsonObject answer = new() { ["access_token"] = access };
        if (tokenType is not null)
        {
            answer["token_type"] = tokenType;
        }

        if (expiresIn is long seconds)
        {
            answer["expires_in"] = seconds;
        }

        if (refresh is not null)
        {
            answer["refresh_token"] = refresh;
        }

        if (idToken is not null)
        {
            answer["id_token"] = idToken;
        }

        return answer.ToJsonString();
    }

    /// <summary>An error answer of the token endpoint (RFC 6749 §5.2).</summary>
    public static HttpResponseMessage ErrorAnswer(string error, HttpStatusCode status = HttpStatusCode.BadRequest, string? description = null)
    {
        JsonObject answer = new() { ["error"] = error };
        if (description is not null)
        {
            answer["error_description"] = description;
        }

        return Json(status, answer.ToJsonString());
    }

    /// <summary>Answers the server's settings and the discovery document.</summary>
    public static void AnswerProvider(CliHarness cli, JsonObject? discovery = null, string? config = null)
    {
        cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, config ?? AuthConfigJson());
        cli.Answer(DiscoveryPath, HttpStatusCode.OK, (discovery ?? Discovery()).ToJsonString());
    }

    /// <summary>The single sign-on settings a signed-in profile records.</summary>
    public static OidcSettings Settings(string? sessionId = SessionId, string? account = Account, bool revocation = true) =>
        new()
        {
            Issuer = Authority,
            ClientId = ClientId,
            Audience = Audience,
            Scopes = ["openid", "profile", "email", "offline_access"],
            TokenEndpoint = TokenEndpoint,
            RevocationEndpoint = revocation ? RevocationEndpoint : null,
            SessionId = sessionId,
            Account = account,
            SignedInAt = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero),
        };

    /// <summary>
    /// Signs a profile in with single sign-on: writes it into <c>config.json</c> with <see cref="Settings"/> and, when
    /// there is an access token, the session into the harness's keyring store through <see cref="OidcSessionStore"/>.
    /// </summary>
    public static async Task<ProfileSettings> SeedSessionAsync(
        CliHarness cli,
        string profile,
        string? access,
        string? refresh,
        DateTimeOffset? expiresAt,
        OidcSettings? settings = null,
        string credentialStore = CredentialStoreFactory.KeyringKind,
        bool current = true)
    {
        ConfigStore store = new(cli.CreateEnvironment());
        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);
        ProfileSettings seeded = new()
        {
            Server = CliHarness.Server,
            CredentialStore = credentialStore,
            SignIn = ProfileSettings.OidcSignIn,
            Oidc = settings ?? Settings(),
            WorkspaceSlug = "acme",
        };
        config.Profiles[profile] = seeded;
        if (current)
        {
            config.CurrentProfile = profile;
        }

        await store.SaveAsync(config, TestContext.Current.CancellationToken);
        if (access is not null)
        {
            OidcSessionStore sessions = new(cli.StoresByKind[credentialStore], profile);
            await sessions.WriteAsync(
                new OidcSession(seeded.Oidc!.SessionId ?? SessionId, access, refresh, expiresAt),
                TestContext.Current.CancellationToken);
        }

        return seeded;
    }

    /// <summary>The fields of a form body, unescaped.</summary>
    public static Dictionary<string, string> Form(string? body)
    {
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        foreach (string pair in (body ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            string name = Uri.UnescapeDataString(pair[..equals].Replace('+', ' '));
            fields[name] = Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' '));
        }

        return fields;
    }

    /// <summary>The names of a form body, in order.</summary>
    public static string[] FormNames(string? body) =>
        (body ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => Uri.UnescapeDataString(pair[..pair.IndexOf('=', StringComparison.Ordinal)]))
            .ToArray();

    /// <summary>The parameters of an address's query, unescaped, in order.</summary>
    public static List<KeyValuePair<string, string>> Query(Uri address) =>
        address.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair =>
            {
                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                return new KeyValuePair<string, string>(
                    Uri.UnescapeDataString(pair[..equals]),
                    Uri.UnescapeDataString(pair[(equals + 1)..]));
            })
            .ToList();

    /// <summary>
    /// Fails, without printing a secret, when one shows up on standard output or error, in <c>config.json</c>, in a
    /// request address, or in a request body other than a form sent to the token or revocation endpoint (which carry
    /// codes, verifiers and tokens by design).
    /// </summary>
    public static void AssertNoTokenLeaked(CliHarness cli, params string[] secrets)
    {
        string configPath = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        string config = File.Exists(configPath) ? File.ReadAllText(configPath) : string.Empty;
        foreach (string secret in secrets.Where(secret => !string.IsNullOrEmpty(secret)))
        {
            Assert.False(cli.Stdout.Contains(secret, StringComparison.Ordinal), "A secret shows up on standard output.");
            Assert.False(cli.Stderr.Contains(secret, StringComparison.Ordinal), "A secret shows up on standard error.");
            Assert.False(config.Contains(secret, StringComparison.Ordinal), "A secret shows up in config.json.");
            bool inAddress = cli.Requests.Any(request => request.Uri.OriginalString.Contains(secret, StringComparison.Ordinal));
            Assert.False(inAddress, "A secret shows up in a request address.");
            bool inBody = cli.Requests.Any(request => (request.Body?.Contains(secret, StringComparison.Ordinal) ?? false)
                && request.Uri.AbsolutePath is not (TokenPath or RevocationPath or DevicePath));
            Assert.False(inBody, "A secret shows up in a request body that may not carry it.");
        }
    }

    /// <summary>The Unix time of an instant, for an <c>exp</c> claim.</summary>
    public static long Unix(DateTimeOffset instant) => instant.ToUnixTimeSeconds();

    /// <summary>A number as text, invariant.</summary>
    public static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}
