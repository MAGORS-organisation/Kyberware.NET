using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Control.Identity;
using Kyberware.Crypto;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;
using Microsoft.AspNetCore.Http;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The webhook routes of the control plane through HTTP against a real PostgreSQL: a subscription
/// is registered with a public https destination and a set of
/// known event types, its signing secret is shown once, a test delivery is attempted synchronously
/// and reported honestly, an event a link produces lands in the outbox once per subscription that
/// asked for it, and the deliveries are listed with their attempt state.
/// </summary>
/// <remarks>
/// Destinations are checked the way targets are: https only, a public address, a name that
/// resolves. <c>example.com</c> qualifies and answers every POST with an error, which is exactly
/// what the test delivery has to report; loopback, link-local and unresolvable hosts are refused,
/// because a delivery to them would be server-side request forgery.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class WebhooksHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Destination = "https://example.com/hooks/kyberware";

    [RequiresDockerFact]
    public async Task Create_ASubscription_ShowsTheSecretOnce_AndListsWithoutIt()
    {
        Fixture fixture = await SeedAsync("webhooks-create");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/webhooks",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"url": "{{Destination}}", "event_types": ["link.quarantined", " link.released "]}"""),
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        JsonElement subscription = document.RootElement;
        Guid id = subscription.GetProperty("id").GetGuid();
        string secret = subscription.GetProperty("secret").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(secret));
        Assert.Equal(Destination, subscription.GetProperty("url").GetString());
        Assert.True(subscription.GetProperty("is_active").GetBoolean());
        Assert.Equal(2, subscription.GetProperty("event_types").GetArrayLength());
        Assert.Equal("link.released", subscription.GetProperty("event_types")[1].GetString());

        // The secret is stored encrypted, never as the value shown to the caller.
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM webhook_subscriptions WHERE id = $1 AND position(convert_to($2, 'UTF8') in secret_encrypted) > 0",
                [id, secret],
                Ct));

        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, "/api/v1/webhooks", Ct);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        string listBody = await listed.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(secret, listBody, StringComparison.Ordinal);
        using JsonDocument list = JsonDocument.Parse(listBody);
        JsonElement item = Assert.Single(list.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(id, item.GetProperty("id").GetGuid());
        Assert.Equal(Destination, item.GetProperty("url").GetString());
    }

    [RequiresDockerTheory]
    [InlineData("http://example.com/hooks", "url")]
    [InlineData("https://localhost/hooks", "url")]
    [InlineData("https://127.0.0.1/hooks", "url")]
    [InlineData("https://169.254.169.254/latest/meta-data/", "url")]
    [InlineData("https://hooks.does-not-resolve.kyberware.test/", "url")]
    [InlineData("not a url", "url")]
    public async Task Create_WithADestinationThatIsNotAPublicHttpsTarget_IsValidationFailedOnTheUrl(string url, string field)
    {
        Fixture fixture = await SeedAsync("webhooks-destination-" + url.Length.ToString(CultureInfo.InvariantCulture));
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/webhooks",
            string.Create(CultureInfo.InvariantCulture, $$"""{"url": {{JsonSerializer.Serialize(url)}}, "event_types": ["link.quarantined"]}"""),
            Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), "no error recorded for " + field);
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM webhook_subscriptions WHERE tenant_id = $1", [fixture.TenantId], Ct));
    }

    [RequiresDockerTheory]
    [InlineData("""{"url": "https://example.com/hooks", "event_types": []}""")]
    [InlineData("""{"url": "https://example.com/hooks", "event_types": ["link.exploded"]}""")]
    public async Task Create_WithUnknownOrMissingEventTypes_IsValidationFailedOnEventTypes(string body)
    {
        Fixture fixture = await SeedAsync("webhooks-events-" + body.Length.ToString(CultureInfo.InvariantCulture));
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty("event_types", out _));
    }

    [RequiresDockerFact]
    public async Task Create_BeyondTheTenantsSubscriptionLimit_Is409()
    {
        Fixture fixture = await SeedAsync("webhooks-limit", settings => settings["Kyberware:Webhooks:MaxSubscriptionsPerTenant"] = "2");
        using HttpClient client = fixture.Host.CreateDirectClient();
        const string body = """{"url": "https://example.com/hooks", "event_types": ["link.quarantined"]}""";

        using HttpResponseMessage first = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks", body, Ct);
        using HttpResponseMessage second = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks", body, Ct);
        using HttpResponseMessage third = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks", body, Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);

        // The CLI client branches on this type.
        using JsonDocument problem = JsonDocument.Parse(await third.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.QuotaExceeded, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(
            2L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM audit_log WHERE action = $1", [CreateWebhook.AuditAction], Ct));

        // A removed webhook keeps its row for the delivery history and takes no place.
        using JsonDocument created = JsonDocument.Parse(await first.Content.ReadAsStringAsync(Ct));
        using HttpResponseMessage removed = await fixture.Key.DeleteAsync(
            client, "/api/v1/webhooks/" + created.RootElement.GetProperty("id").GetString(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using HttpResponseMessage next = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks", body, Ct);
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Create_WhenTheSigningKeysCannotBeRead_StoresNothing()
    {
        Fixture fixture = await SeedAsync("webhooks-no-keys");
        using HttpClient client = fixture.Host.CreateDirectClient();
        _ = await Sql.ExecuteAsync(Database.DataSource, "ALTER TABLE signing_keys RENAME TO signing_keys_away", cancellationToken: Ct);

        foreach (string accept in (string[])["application/json", "text/html"])
        {
            using HttpResponseMessage response = await fixture.Key.SendRawAsync(
                client,
                HttpMethod.Post,
                "/api/v1/webhooks",
                """{"url": "https://example.com/hooks", "event_types": ["link.quarantined"]}""",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["Accept"] = accept },
                Ct);

            // The answer comes from the exception handler. It has the headers of each other answer, and it does not say
            // what failed.
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(ProblemCodes.InternalError, problem.RootElement.GetProperty("type").GetString());
            Assert.DoesNotContain("signing_keys", problem.RootElement.GetRawText(), StringComparison.Ordinal);
            Assert.Equal(["1"], response.Headers.GetValues("Kyberware-Api-Version"));
            Assert.Equal(["nosniff"], response.Headers.GetValues("X-Content-Type-Options"));
        }

        // Only the answer shows the secret. A subscription without an answer has a secret that nobody knows.
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM webhook_subscriptions", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task Create_RequiresAnOwner_AndListingAnAdmin()
    {
        Fixture fixture = await SeedAsync("webhooks-roles");
        ControlCredentials admin = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "admin", Ct);
        ControlCredentials editor = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "editor", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        const string body = """{"url": "https://example.com/hooks", "event_types": ["link.quarantined"]}""";

        using HttpResponseMessage adminCreate = await admin.PostRawAsync(client, "/api/v1/webhooks", body, Ct);
        using HttpResponseMessage adminList = await admin.GetAsync(client, "/api/v1/webhooks", Ct);
        using HttpResponseMessage editorList = await editor.GetAsync(client, "/api/v1/webhooks", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, adminCreate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, adminList.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, editorList.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Test_DeliversASignedTestEventSynchronously_AndReportsTheEndpointsAnswer()
    {
        Fixture fixture = await SeedAsync("webhooks-test");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid id = await CreateSubscriptionAsync(fixture, client, Destination, "link.quarantined");

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks/" + id.ToString() + "/test", "{}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        JsonElement result = document.RootElement;

        // example.com answers a POST with an error status: reachable, not accepted. That is an
        // honest "failed" with the status the endpoint gave, not an exception and not a success.
        Assert.False(result.GetProperty("delivered").GetBoolean());
        Assert.Equal("failed", result.GetProperty("outcome").GetString());
        Assert.True(result.GetProperty("elapsed_ms").GetInt32() >= 0);

        // The destination is a third party: it answers, but what it answers is not this
        // repository's to promise. Read the status defensively and say what happened when it is
        // absent, so an unreachable endpoint reads as that rather than as a key lookup crash.
        Assert.True(
            result.TryGetProperty("response_code", out JsonElement code) && code.ValueKind != JsonValueKind.Null,
            "the destination never answered: " + (result.TryGetProperty("error", out JsonElement error)
                ? error.GetString()
                : "no error reported"));
        Assert.True(code.GetInt32() >= 400, "a destination that answers 2xx is a delivery, not a failure");
        using JsonDocument payload = JsonDocument.Parse(result.GetProperty("payload").GetString()!);
        Assert.Equal("webhook.test", payload.RootElement.GetProperty("event").GetString());

        using HttpResponseMessage unknown = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks/" + Guid.NewGuid().ToString() + "/test", "{}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Test_AgainstAnEndpointTheSuiteOwns_ArrivesSignedAndVerifiable()
    {
        // The signature is the whole security story of a webhook: a subscriber who cannot verify
        // it has to trust the network. Its algorithm is covered by unit, contract and security
        // tests, but whether a delivery actually leaves the host carrying a header that verifies
        // was covered nowhere, because every other test points at a public address that refuses
        // the request before it can be read. This one listens and reads what arrived.
        await using CapturingEndpoint endpoint = await CapturingEndpoint.StartAsync(StatusCodes.Status202Accepted, Ct);

        Fixture fixture = await SeedAsync(
            "webhooks-signed",
            settings => settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/webhooks",
            "{\"url\": " + JsonSerializer.Serialize(endpoint.Url) + ", \"event_types\": [\"link.quarantined\"]}",
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Guid id;
        byte[] secret;

        using (JsonDocument subscription = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)))
        {
            id = subscription.RootElement.GetProperty("id").GetGuid();
            secret = Convert.FromBase64String(subscription.RootElement.GetProperty("secret").GetString()!);
        }

        using HttpResponseMessage delivery = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/webhooks/" + id.ToString() + "/test",
            "{}",
            Ct);

        Assert.Equal(HttpStatusCode.OK, delivery.StatusCode);
        using JsonDocument result = JsonDocument.Parse(await delivery.Content.ReadAsStringAsync(Ct));
        Assert.True(
            result.RootElement.GetProperty("delivered").GetBoolean(),
            "the delivery did not reach the endpoint: outcome "
            + result.RootElement.GetProperty("outcome").GetString()
            + ", error " + (result.RootElement.TryGetProperty("error", out JsonElement why)
                ? why.GetString()
                : "(none reported)"));
        Assert.Equal("delivered", result.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(StatusCodes.Status202Accepted, result.RootElement.GetProperty("response_code").GetInt32());

        CapturedRequest arrived = await endpoint.WaitAsync(Ct);

        Assert.Equal(WebhookEventTypes.Test, arrived.Headers["Kyberware-Event"]);
        Assert.Equal("HS256+Ed25519", arrived.Headers[WebhookSignature.AlgorithmHeader]);
        Assert.True(
            WebhookSignature.VerifySymmetric(
                arrived.Headers[WebhookSignature.SignatureHeader],
                System.Text.Encoding.UTF8.GetBytes(arrived.Body),
                secret,
                DateTimeOffset.UtcNow,
                TimeSpan.FromMinutes(5)),
            "the delivery carried a signature the subscriber cannot verify with the secret it was given");

        // The same verification over a body the attacker changed must fail, or the assertion above
        // would pass for a signature that covers nothing.
        Assert.False(
            WebhookSignature.VerifySymmetric(
                arrived.Headers[WebhookSignature.SignatureHeader],
                System.Text.Encoding.UTF8.GetBytes(arrived.Body.Replace("webhook.test", "link.quarantined", StringComparison.Ordinal)),
                secret,
                DateTimeOffset.UtcNow,
                TimeSpan.FromMinutes(5)),
            "the signature verified over a body it did not cover");

        using JsonDocument payload = JsonDocument.Parse(arrived.Body);
        Assert.Equal(WebhookEventTypes.Test, payload.RootElement.GetProperty("event").GetString());
    }

    [RequiresDockerFact]
    public async Task Test_WithAPostQuantumKeyOfTheOperator_ArrivesWithBothSlotsReadable_AndNamesTheAlgorithm()
    {
        await using CapturingEndpoint endpoint = await CapturingEndpoint.StartAsync(StatusCodes.Status202Accepted, Ct);

        SigningKeyMaterial own = SigningKeyFactory.Generate(
            SignatureAlgorithms.Ed25519MlDsa65, SigningKeyPurposes.Webhook, DateTimeOffset.UnixEpoch, notAfter: null);

        Fixture fixture = await SeedAsync(
            "webhooks-own-key",
            settings =>
            {
                settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true";
                settings["Kyberware:Crypto:HybridPqEnabled"] = "true";
                settings["Kyberware:Crypto:Keys:0:Kid"] = "own-2026-12";
                settings["Kyberware:Crypto:Keys:0:Algorithm"] = own.AlgorithmId;
                settings["Kyberware:Crypto:Keys:0:PrivateKey"] = Convert.ToBase64String(own.PrivateKey);
                settings["Kyberware:Crypto:Keys:0:Purpose"] = SigningKeyPurposes.Webhook;
            });
        using HttpClient client = fixture.Host.CreateDirectClient();

        // Before anything was signed: a receiver may ask first.
        using JsonDocument jwks = JsonDocument.Parse(await client.GetStringAsync("/.well-known/jwks.json", Ct));
        JsonElement published = Assert.Single(
            jwks.RootElement.GetProperty("keys").EnumerateArray(),
            key => key.GetProperty("kid").GetString() == "own-2026-12");

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/webhooks",
            "{\"url\": " + JsonSerializer.Serialize(endpoint.Url) + ", \"event_types\": [\"link.quarantined\"]}",
            Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument subscription = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Assert.Equal("own-2026-12", subscription.RootElement.GetProperty("signing_key_id").GetString());

        using HttpResponseMessage sent = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/webhooks/" + subscription.RootElement.GetProperty("id").GetGuid().ToString() + "/test",
            "{}",
            Ct);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);

        CapturedRequest arrived = await endpoint.WaitAsync(Ct);
        string header = arrived.Headers[WebhookSignature.SignatureHeader];
        byte[] body = Encoding.UTF8.GetBytes(arrived.Body);

        Assert.Equal("HS256+" + published.GetProperty("alg").GetString(), arrived.Headers[WebhookSignature.AlgorithmHeader]);
        Assert.True(WebhookSignature.VerifySymmetric(
            header,
            body,
            Convert.FromBase64String(subscription.RootElement.GetProperty("secret").GetString()!),
            DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(5)));

        Assert.True(WebhookSignature.TryParse(header, out WebhookSignatureHeader parsed));
        Assert.True(SigningKeyFactory.CreateVerificationKey(new SigningKeyMaterial
        {
            Kid = parsed.Kid!,
            AlgorithmId = published.GetProperty("alg").GetString()!,
            PublicKey = Base64Url.DecodeFromChars(published.GetProperty("public_key").GetString()),
        }).Verify(
            Encoding.UTF8.GetBytes(
                $"{parsed.UnixSeconds}.{subscription.RootElement.GetProperty("id").GetString()}.{arrived.Body}"),
            parsed.V2));
    }

    [RequiresDockerFact]
    public async Task ADeliveryThatIsDue_WhileTheSigningKeysCannotBeRead_IsNotGivenUp_AndArrivesLater()
    {
        await using CapturingEndpoint endpoint = await CapturingEndpoint.StartAsync(StatusCodes.Status202Accepted, Ct);
        Fixture fixture = await SeedAsync(
            "webhooks-keys-later",
            settings => settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid webhook = await CreateSubscriptionAsync(fixture, client, endpoint.Url, "link.created");

        using HttpResponseMessage link = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"domain_id": "{{fixture.DomainId}}", "slug": "keys-later", "target_url": "https://example.com/landing"}"""),
            Ct);
        Assert.Equal(HttpStatusCode.Created, link.StatusCode);
        _ = await Sql.ExecuteAsync(Database.DataSource, "ALTER TABLE signing_keys RENAME TO signing_keys_away", cancellationToken: Ct);

        // Another replica, which has not read the keys yet, sends the deliveries.
        using HttpClient dispatcher = StartControl(settings =>
        {
            settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true";
            settings["Kyberware:Webhooks:PollIntervalSeconds"] = "1";
            settings["Kyberware:Persistence:WebhookLeaseSeconds"] = "5";
            KyberwareTestSettings.RunOnly(settings, "WebhookDispatch");
        }).CreateDirectClient();

        // Claimed a second time, so the first pass failed and left the delivery alone.
        await Eventually.TrueAsync(
            async () => await Sql.ScalarAsync<int>(
                Database.DataSource,
                "SELECT max(attempt) FROM webhook_deliveries WHERE status = 'pending'",
                cancellationToken: Ct) >= 2,
            "the dispatcher to claim the delivery again",
            Ct,
            TimeSpan.FromSeconds(30));

        _ = await Sql.ExecuteAsync(Database.DataSource, "ALTER TABLE signing_keys_away RENAME TO signing_keys", cancellationToken: Ct);

        CapturedRequest arrived = await endpoint.WaitAsync(Ct);
        Assert.Equal("link.created", arrived.Headers["Kyberware-Event"]);

        // The key of v2 signs for each tenant, so the signature fits only the webhook that got the delivery.
        Assert.True(WebhookSignature.TryParse(arrived.Headers[WebhookSignature.SignatureHeader], out WebhookSignatureHeader parsed));
        using JsonDocument jwks = JsonDocument.Parse(await client.GetStringAsync("/.well-known/jwks.json", Ct));
        JsonElement published = Assert.Single(
            jwks.RootElement.GetProperty("keys").EnumerateArray(), key => key.GetProperty("kid").GetString() == parsed.Kid);
        VerificationKey key = SigningKeyFactory.CreateVerificationKey(new SigningKeyMaterial
        {
            Kid = parsed.Kid!,
            AlgorithmId = published.GetProperty("alg").GetString()!,
            PublicKey = Base64Url.DecodeFromChars(published.GetProperty("x").GetString()),
        });
        Assert.True(key.Verify(Encoding.UTF8.GetBytes($"{parsed.UnixSeconds}.{webhook}.{arrived.Body}"), parsed.V2));
        Assert.False(key.Verify(Encoding.UTF8.GetBytes($"{parsed.UnixSeconds}.{Guid.NewGuid()}.{arrived.Body}"), parsed.V2));
    }

    /// <summary>
    /// The error of a delivery can have a text that the endpoint of a tenant sent, and PostgreSQL stores no U+0000. A pass ends
    /// at its first error, so the deliveries behind this one would wait, also the ones of all other tenants.
    /// </summary>
    [RequiresDockerFact]
    public async Task AnAnswerThatPostgreSqlCannotStore_DoesNotHoldBackTheNextDelivery()
    {
        await using CapturingEndpoint endpoint = await CapturingEndpoint.StartAsync(StatusCodes.Status202Accepted, Ct);
        using TcpListener odd = new(IPAddress.Loopback, 0);
        odd.Start();
        Task answered = AnswerAsync();
        Fixture fixture = await SeedAsync(
            "webhooks-odd-answer",
            settings => settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid first = await CreateSubscriptionAsync(
            fixture, client, string.Create(CultureInfo.InvariantCulture, $"http://{odd.LocalEndpoint}/hook"), "link.created");
        _ = await CreateSubscriptionAsync(fixture, client, endpoint.Url, "link.created");
        using HttpResponseMessage link = await fixture.Key.PostRawAsync(
            client, "/api/v1/links", $$"""{"domain_id": "{{fixture.DomainId}}", "slug": "odd-answer", "target_url": "https://example.com/landing"}""", Ct);
        Assert.Equal(HttpStatusCode.Created, link.StatusCode);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE webhook_deliveries SET next_attempt_at = next_attempt_at - interval '1 minute' WHERE subscription_id = $1",
            [first],
            Ct);

        // The lease is so long that only one pass can send the second delivery.
        using HttpClient dispatcher = StartControl(settings =>
        {
            settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true";
            settings["Kyberware:Webhooks:PollIntervalSeconds"] = "1";
            settings["Kyberware:Persistence:WebhookLeaseSeconds"] = "3600";
            KyberwareTestSettings.RunOnly(settings, "WebhookDispatch");
        }).CreateDirectClient();

        _ = await endpoint.WaitAsync(Ct);
        await answered;
        Assert.Contains(
            "not now",
            await Sql.ScalarAsync<string>(
                Database.DataSource, "SELECT last_error FROM webhook_deliveries WHERE subscription_id = $1", [first], Ct),
            StringComparison.Ordinal);

        async Task AnswerAsync()
        {
            using TcpClient connection = await odd.AcceptTcpClientAsync(Ct);
            await using NetworkStream stream = connection.GetStream();
            byte[] request = new byte[65536];
            int read = 0;

            // The payload is one JSON object, and no header of the request has a brace.
            while (Encoding.UTF8.GetString(request, 0, read) is not [.., '}'])
            {
                read += await stream.ReadAsync(request.AsMemory(read), Ct);
            }

            await stream.WriteAsync("HTTP/1.1 500 not\0now\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), Ct);
        }
    }

    [RequiresDockerFact]
    public async Task AQuarantine_LandsInTheOutboxOncePerSubscriptionThatAskedForIt()
    {
        Fixture fixture = await SeedAsync("webhooks-outbox");
        using HttpClient client = fixture.Host.CreateDirectClient();
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "watched", "https://example.com/", cancellationToken: Ct);
        Guid interested = await CreateSubscriptionAsync(fixture, client, Destination, "link.quarantined", "link.released");
        Guid indifferent = await CreateSubscriptionAsync(fixture, client, "https://example.com/other", "domain.verification_failed");

        using HttpResponseMessage quarantined = await fixture.Key.PostRawAsync(
            client,
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/admin/links/{linkId}/quarantine"),
            """{"reason": "Confirmed phishing."}""",
            Ct);
        Assert.Equal(HttpStatusCode.NoContent, quarantined.StatusCode);

        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, "/api/v1/webhooks/deliveries?include_payload=true", Ct);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(Ct));
        JsonElement delivery = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(interested, delivery.GetProperty("subscription_id").GetGuid());
        Assert.Equal("link.quarantined", delivery.GetProperty("event_type").GetString());
        Assert.Equal("pending", delivery.GetProperty("status").GetString());
        Assert.Equal(0, delivery.GetProperty("attempt").GetInt32());
        using JsonDocument payload = JsonDocument.Parse(delivery.GetProperty("payload").GetString()!);
        Assert.Equal("link.quarantined", payload.RootElement.GetProperty("event").GetString());

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM webhook_deliveries WHERE subscription_id = $1",
                [indifferent],
                Ct));

        using HttpResponseMessage filtered = await fixture.Key.GetAsync(client, "/api/v1/webhooks/deliveries?subscription_id=" + indifferent.ToString(), Ct);
        using JsonDocument none = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, none.RootElement.GetProperty("items").GetArrayLength());

        using HttpResponseMessage plain = await fixture.Key.GetAsync(client, "/api/v1/webhooks/deliveries", Ct);
        Assert.DoesNotContain("payload", await plain.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task AQuarantineWhoseOutboxRowIsRefused_LeavesTheLinkInService()
    {
        Fixture fixture = await SeedAsync("webhooks-atomic-quarantine");
        using HttpClient client = fixture.Host.CreateDirectClient();
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "atomic", "https://example.com/", cancellationToken: Ct);
        Guid subscription = await CreateSubscriptionAsync(fixture, client, Destination, "link.quarantined");

        await using (await OutboxRefusal.BeginAsync(Database.DataSource, subscription, Ct))
        {
            using HttpResponseMessage quarantined = await fixture.Key.PostRawAsync(
                client,
                string.Create(CultureInfo.InvariantCulture, $"/api/v1/admin/links/{linkId}/quarantine"),
                """{"reason": "Confirmed phishing."}""",
                Ct);
            Assert.Equal(HttpStatusCode.InternalServerError, quarantined.StatusCode);
        }

        // The state change and its announcement commit together or not at all. Without the event
        // the link stays in service, so the tenant is never left uninformed about a takedown.
        Assert.Null(
            await Sql.ScalarAsync<DateTime?>(
                Database.DataSource,
                "SELECT quarantined_at FROM links WHERE id = $1",
                [linkId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task AReleaseWhoseOutboxRowIsRefused_LeavesTheLinkQuarantined()
    {
        Fixture fixture = await SeedAsync("webhooks-atomic-release");
        using HttpClient client = fixture.Host.CreateDirectClient();
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "atomic-release", "https://example.com/", cancellationToken: Ct);

        using HttpResponseMessage quarantined = await fixture.Key.PostRawAsync(
            client,
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/admin/links/{linkId}/quarantine"),
            """{"reason": "Confirmed phishing."}""",
            Ct);
        Assert.Equal(HttpStatusCode.NoContent, quarantined.StatusCode);

        Guid subscription = await CreateSubscriptionAsync(fixture, client, Destination, "link.released");

        await using (await OutboxRefusal.BeginAsync(Database.DataSource, subscription, Ct))
        {
            using HttpResponseMessage released = await fixture.Key.PostRawAsync(
                client,
                string.Create(CultureInfo.InvariantCulture, $"/api/v1/admin/links/{linkId}/quarantine/release"),
                """{"reason": "Appeal accepted."}""",
                Ct);
            Assert.Equal(HttpStatusCode.InternalServerError, released.StatusCode);
        }

        Assert.NotNull(
            await Sql.ScalarAsync<DateTime?>(
                Database.DataSource,
                "SELECT quarantined_at FROM links WHERE id = $1",
                [linkId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task LinkWrites_LandInTheOutboxOncePerSubscriptionThatAskedForThem_AndRefusedWritesDoNot()
    {
        Fixture fixture = await SeedAsync("webhooks-link-writes");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid both = await CreateSubscriptionAsync(fixture, client, Destination, "link.created", "link.updated");
        Guid createsOnly = await CreateSubscriptionAsync(fixture, client, "https://example.com/creates", "link.created");
        Guid indifferent = await CreateSubscriptionAsync(fixture, client, "https://example.com/other", "link.quarantined");
        string body = string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"domain_id": "{{fixture.DomainId}}", "slug": "Watched-Link", "target_url": "https://example.com/landing"}""");

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(client, "/api/v1/links", body, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string linkId;

        using (JsonDocument link = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)))
        {
            linkId = link.RootElement.GetProperty("id").GetString()!;
        }

        // Two refused writes: the same slug again, and a target cleared to nothing. Neither stored
        // anything, so neither may promise a receiver that something happened.
        using HttpResponseMessage taken = await fixture.Key.PostRawAsync(client, "/api/v1/links", body, Ct);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        using HttpResponseMessage cleared = await fixture.Key.PatchRawAsync(client, "/api/v1/links/" + linkId, """{"target_url": ""}""", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, cleared.StatusCode);

        using HttpResponseMessage renamed = await fixture.Key.PatchRawAsync(client, "/api/v1/links/" + linkId, """{"title": "Renamed"}""", Ct);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);

        IReadOnlyList<OutboxRow> rows = await OutboxAsync(fixture, client);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal("pending", row.Status));

        OutboxRow createdForBoth = Assert.Single(rows, row => row.SubscriptionId == both && row.EventType == "link.created");
        OutboxRow createdForOne = Assert.Single(rows, row => row.SubscriptionId == createsOnly);
        OutboxRow updated = Assert.Single(rows, row => row.SubscriptionId == both && row.EventType == "link.updated");
        Assert.Equal("link.created", createdForOne.EventType);

        // One event, rendered once: every subscription receives the same bytes.
        Assert.Equal(createdForBoth.Payload, createdForOne.Payload);
        AssertAnnounces(createdForBoth.Payload, "link.created", linkId, fixture.DomainId, "1");
        AssertAnnounces(updated.Payload, "link.updated", linkId, fixture.DomainId, "2");

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM webhook_deliveries WHERE subscription_id = $1",
                [indifferent],
                Ct));
    }

    [RequiresDockerFact]
    public async Task ABulkImport_AnnouncesEveryLinkItCreated_AndNoRowItRefused()
    {
        Fixture fixture = await SeedAsync("webhooks-link-bulk");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid subscription = await CreateSubscriptionAsync(fixture, client, Destination, "link.created", "link.updated");
        string batch = string.Join(
            "\n",
            BulkRow("first", fixture.DomainId, "bulk-first"),
            BulkRow("refused", fixture.DomainId, "api"),
            BulkRow("second", fixture.DomainId, "bulk-second"));

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/v1/links/bulk", UriKind.Relative));
        request.Headers.Add(KyberwareKeyAuthenticationOptions.ApiKeyHeader, fixture.Key.Token);
        request.Content = new StringContent(batch, Encoding.UTF8, "application/x-ndjson");
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Dictionary<string, string> createdIds = new(StringComparer.Ordinal);

        foreach (string line in (await response.Content.ReadAsStringAsync(Ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using JsonDocument result = JsonDocument.Parse(line);

            if (result.RootElement.GetProperty("ok").GetBoolean())
            {
                createdIds[result.RootElement.GetProperty("ref").GetString()!] = result.RootElement.GetProperty("id").GetString()!;
            }
        }

        // "api" is a reserved slug: that row fails on its own and the batch goes on.
        Assert.Equal(["first", "second"], createdIds.Keys.Order(StringComparer.Ordinal));

        IReadOnlyList<OutboxRow> rows = await OutboxAsync(fixture, client);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(subscription, row.SubscriptionId));
        Assert.All(rows, row => Assert.Equal("link.created", row.EventType));

        List<string> announced = [];

        foreach (OutboxRow row in rows)
        {
            using JsonDocument payload = JsonDocument.Parse(row.Payload);
            announced.Add(payload.RootElement.GetProperty("data").GetProperty("link_id").GetString()!);
        }

        Assert.Equal(createdIds.Values.Order(StringComparer.Ordinal), announced.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The middle row is refused by the database itself, not by validation: each of its incompressible Open
    /// Graph texts is within its limit, but together they exceed the one of the resolve index (SQLSTATE 54000). No
    /// delivery may exist for it, which only holds when the delivery is written in the same
    /// transaction as the link, and the refused row must leave nothing tracked behind that would
    /// fail the rows after it.
    /// </summary>
    [RequiresDockerFact]
    public async Task ABulkRowTheDatabaseRefuses_IsNotAnnounced_AndTheRowsAfterItStillSucceed()
    {
        Fixture fixture = await SeedAsync("webhooks-link-db-refused");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid subscription = await CreateSubscriptionAsync(fixture, client, Destination, "link.created");
        string batch = string.Join(
            "\n",
            BulkRow("before", fixture.DomainId, "db-refused-before"),
            string.Create(
                CultureInfo.InvariantCulture,
                $$$$"""{"ref": "too-large", "link": {"domain_id": "{{{{fixture.DomainId}}}}", "slug": "db-refused-big", "target_url": "https://example.com/landing", "og": {"title": "{{{{Incompressible()}}}}", "description": "{{{{Incompressible()}}}}", "site_name": "{{{{Incompressible()}}}}"}}}"""),
            BulkRow("after", fixture.DomainId, "db-refused-after"));

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/v1/links/bulk", UriKind.Relative));
        request.Headers.Add(KyberwareKeyAuthenticationOptions.ApiKeyHeader, fixture.Key.Token);
        request.Content = new StringContent(batch, Encoding.UTF8, "application/x-ndjson");
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Dictionary<string, string> createdIds = new(StringComparer.Ordinal);
        string? refusedError = null;

        foreach (string line in (await response.Content.ReadAsStringAsync(Ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using JsonDocument result = JsonDocument.Parse(line);
            string reference = result.RootElement.GetProperty("ref").GetString()!;

            if (result.RootElement.GetProperty("ok").GetBoolean())
            {
                createdIds[reference] = result.RootElement.GetProperty("id").GetString()!;
            }
            else if (reference == "too-large")
            {
                refusedError = result.RootElement.GetProperty("error").GetString();
            }
        }

        Assert.Equal(ProblemCodes.LinkTooLarge, refusedError);
        Assert.Equal(["after", "before"], createdIds.Keys.Order(StringComparer.Ordinal));

        IReadOnlyList<OutboxRow> rows = await OutboxAsync(fixture, client);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(subscription, row.SubscriptionId));
        Assert.All(rows, row => Assert.Equal("link.created", row.EventType));

        List<string> announced = [];

        foreach (OutboxRow row in rows)
        {
            using JsonDocument payload = JsonDocument.Parse(row.Payload);
            announced.Add(payload.RootElement.GetProperty("data").GetProperty("link_id").GetString()!);
        }

        Assert.Equal(createdIds.Values.Order(StringComparer.Ordinal), announced.Order(StringComparer.Ordinal));

        // 2,048 characters, the most of such a text.
        static string Incompressible() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(1_536));
    }

    [RequiresDockerFact]
    public async Task ReplayDead_QueuesTheDeadDeliveriesOfActiveSubscriptionsAgain_AndNoOthers()
    {
        Fixture fixture = await SeedAsync("webhooks-replay-dead");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid active = await CreateSubscriptionAsync(fixture, client, Destination, "link.created");
        Guid inactive = await CreateSubscriptionAsync(fixture, client, Destination, "link.created");
        Guid dead = await SeedDeliveryAsync(fixture, active, "dead");
        Guid delivered = await SeedDeliveryAsync(fixture, active, "delivered");
        Guid unreachable = await SeedDeliveryAsync(fixture, inactive, "dead");
        using HttpResponseMessage deactivated = await fixture.Key.DeleteAsync(client, "/api/v1/webhooks/" + inactive.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, deactivated.StatusCode);

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks/deliveries/replay-dead", "{}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument replayed = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, replayed.RootElement.GetProperty("replayed_count").GetInt32());
        Assert.Equal(dead, Assert.Single(replayed.RootElement.GetProperty("delivery_ids").EnumerateArray()).GetGuid());

        // The answer is only worth something if the dispatcher finds the delivery due.
        Assert.Equal("pending|0|due", await DeliveryAsync(dead));
        Assert.Equal("delivered|8|not due", await DeliveryAsync(delivered));
        Assert.Equal("dead|8|not due", await DeliveryAsync(unreachable));

        // Nothing is left for a second call.
        using HttpResponseMessage again = await fixture.Key.PostRawAsync(client, "/api/v1/webhooks/deliveries/replay-dead", "{}", Ct);
        using JsonDocument nothing = JsonDocument.Parse(await again.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, nothing.RootElement.GetProperty("replayed_count").GetInt32());
    }

    [RequiresDockerFact]
    public async Task Delete_DeactivatesTheSubscription_AndAnotherTenantsIs404()
    {
        Fixture fixture = await SeedAsync("webhooks-delete");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "webhooks-delete-other", cancellationToken: Ct);
        ControlCredentials otherKey = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, otherTenant, "owner", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid id = await CreateSubscriptionAsync(fixture, client, Destination, "link.quarantined");

        using HttpResponseMessage foreign = await otherKey.DeleteAsync(client, "/api/v1/webhooks/" + id.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        using HttpResponseMessage deleted = await fixture.Key.DeleteAsync(client, "/api/v1/webhooks/" + id.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // A delete deactivates and keeps the row, so the deliveries it received stay explicable;
        // deactivating again changes nothing and says so with the same 204.
        using HttpResponseMessage again = await fixture.Key.DeleteAsync(client, "/api/v1/webhooks/" + id.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);

        // The list has a removed subscription only when the client asks for it.
        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, "/api/v1/webhooks", Ct);
        using JsonDocument list = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, list.RootElement.GetProperty("items").GetArrayLength());

        using HttpResponseMessage all = await fixture.Key.GetAsync(client, "/api/v1/webhooks?include_deleted=true", Ct);
        using JsonDocument allList = JsonDocument.Parse(await all.Content.ReadAsStringAsync(Ct));
        JsonElement removed = Assert.Single(allList.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(id, removed.GetProperty("id").GetGuid());
        Assert.False(removed.GetProperty("is_active").GetBoolean());
    }

    private static async Task<Guid> CreateSubscriptionAsync(Fixture fixture, HttpClient client, string url, params string[] eventTypes)
    {
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/webhooks",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"url": {{JsonSerializer.Serialize(url)}}, "event_types": {{JsonSerializer.Serialize(eventTypes)}}}"""),
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        return document.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<IReadOnlyList<OutboxRow>> OutboxAsync(Fixture fixture, HttpClient client)
    {
        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, "/api/v1/webhooks/deliveries?include_payload=true", Ct);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(Ct));

        return
        [
            .. document.RootElement.GetProperty("items").EnumerateArray().Select(delivery => new OutboxRow(
                delivery.GetProperty("subscription_id").GetGuid(),
                delivery.GetProperty("event_type").GetString()!,
                delivery.GetProperty("status").GetString()!,
                delivery.GetProperty("payload").GetString()!)),
        ];
    }

    private Task<Guid> SeedDeliveryAsync(Fixture fixture, Guid subscriptionId, string status) =>
        Sql.ScalarAsync<Guid>(
            Database.DataSource,
            """
            INSERT INTO webhook_deliveries (tenant_id, subscription_id, event_type, status, attempt)
            VALUES ($1, $2, 'link.created', $3, 8)
            RETURNING id
            """,
            [fixture.TenantId, subscriptionId, status],
            Ct);

    private Task<string?> DeliveryAsync(Guid id) =>
        Sql.ScalarAsync<string>(
            Database.DataSource,
            """
            SELECT status || '|' || attempt || '|' || CASE WHEN next_attempt_at <= now() THEN 'due' ELSE 'not due' END
            FROM webhook_deliveries
            WHERE id = $1
            """,
            [id],
            Ct);

    private static void AssertAnnounces(string body, string eventType, string linkId, Guid domainId, string version)
    {
        using JsonDocument payload = JsonDocument.Parse(body);
        Assert.Equal(eventType, payload.RootElement.GetProperty("event").GetString());
        JsonElement data = payload.RootElement.GetProperty("data");
        Assert.Equal(linkId, data.GetProperty("link_id").GetString());
        Assert.Equal(domainId, data.GetProperty("domain_id").GetGuid());
        Assert.Equal("watched-link", data.GetProperty("slug").GetString());
        Assert.Equal(version, data.GetProperty("version").GetString());
    }

    private static string BulkRow(string reference, Guid domainId, string slug) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $$$"""{"ref": "{{{reference}}}", "link": {"domain_id": "{{{domainId}}}", "slug": "{{{slug}}}", "target_url": "https://example.com/landing"}}""");

    private async Task<Fixture> SeedAsync(string name, Action<Dictionary<string, string?>>? configure = null)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> controlHost = StartControl(settings =>
        {
            // The outbox test quarantines through the operator route; every fixture may be the operator.
            settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString();
            configure?.Invoke(settings);
        });
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(controlHost, Database, tenantId, "owner", Ct);
        return new Fixture(controlHost, key, tenantId, domainId);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId,
        Guid DomainId);

    private sealed record OutboxRow(Guid SubscriptionId, string EventType, string Status, string Payload);
}
