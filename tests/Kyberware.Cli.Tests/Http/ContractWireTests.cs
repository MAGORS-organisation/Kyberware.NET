using System.Text.Json;

using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Http;

/// <summary>
/// The eight contracts part 7 moved from the control plane into <c>Kyberware.Domain.Contracts</c>: the
/// CLI reads the server's answers and writes the server's request bodies in the wire form of
/// <see cref="KyberwareJson.Default"/> (snake_case, nulls left out).
/// </summary>
public sealed class ContractWireTests
{
    [Theory]
    [InlineData(typeof(WebhookCreatedResponse))]
    [InlineData(typeof(TestWebhookResponse))]
    [InlineData(typeof(WebhookDeliveryReplayResponse))]
    [InlineData(typeof(UpdateTenantRequest))]
    [InlineData(typeof(TriageDecisionRequest))]
    [InlineData(typeof(QuarantineDecisionRequest))]
    [InlineData(typeof(InstallErasureResponse))]
    [InlineData(typeof(TenantExportManifest))]
    public void The_moved_contracts_live_in_the_shared_kernel(Type type)
    {
        Assert.Equal("Kyberware.Domain.Contracts", type.Namespace);
        Assert.Same(typeof(WebhookResponse).Assembly, type.Assembly);
    }

    [Fact]
    public void A_created_webhook_is_read_with_its_secret()
    {
        const string json = """
            {"id":"0193a7c2-4b1e-7c3d-9a2f-6e8d1c4b7a90","url":"https://hooks.example.com/kyberware",
            "event_types":["attribution.created","link.quarantined"],"is_active":true,
            "created_at":"2026-12-01T10:00:00+00:00","secret":"c2lnbmluZy1zZWNyZXQ=","signing_key_id":"k1"}
            """;

        WebhookCreatedResponse created = Read<WebhookCreatedResponse>(json);

        Assert.Equal(Guid.Parse("0193a7c2-4b1e-7c3d-9a2f-6e8d1c4b7a90"), created.Id);
        Assert.Equal("https://hooks.example.com/kyberware", created.Url);
        Assert.Equal(["attribution.created", "link.quarantined"], created.EventTypes.ToArray());
        Assert.True(created.IsActive);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), created.CreatedAt);
        Assert.Equal("c2lnbmluZy1zZWNyZXQ=", created.Secret);
        Assert.Equal("k1", created.SigningKeyId);
    }

    [Fact]
    public void A_test_result_is_read_with_and_without_an_answer()
    {
        TestWebhookResponse delivered = Read<TestWebhookResponse>(
            """{"delivered":true,"outcome":"delivered","response_code":204,"elapsed_ms":120,"payload":"{}","signing_key_id":"k1"}""");
        TestWebhookResponse failed = Read<TestWebhookResponse>(
            """{"delivered":false,"outcome":"failed","error":"The endpoint did not answer.","elapsed_ms":10000,"payload":"{}"}""");

        Assert.True(delivered.Delivered);
        Assert.Equal("delivered", delivered.Outcome);
        Assert.Equal(204, delivered.ResponseCode);
        Assert.Null(delivered.Error);
        Assert.Equal(120, delivered.ElapsedMs);
        Assert.Equal("k1", delivered.SigningKeyId);
        Assert.False(failed.Delivered);
        Assert.Equal("failed", failed.Outcome);
        Assert.Null(failed.ResponseCode);
        Assert.Equal("The endpoint did not answer.", failed.Error);
        Assert.Equal(10000, failed.ElapsedMs);
        Assert.Equal("{}", failed.Payload);
        Assert.Null(failed.SigningKeyId);
    }

    [Fact]
    public void A_replay_answer_is_read_with_its_delivery_ids()
    {
        WebhookDeliveryReplayResponse replayed = Read<WebhookDeliveryReplayResponse>(
            """{"replayed_count":2,"delivery_ids":["0193a7c2-4b1e-7c3d-9a2f-3e5f7a1c2d84","0193a7c2-4b1e-7c3d-9a2f-4b6c8d2e3f95"]}""");

        Assert.Equal(2, replayed.ReplayedCount);
        Assert.Equal(
            [Guid.Parse("0193a7c2-4b1e-7c3d-9a2f-3e5f7a1c2d84"), Guid.Parse("0193a7c2-4b1e-7c3d-9a2f-4b6c8d2e3f95")],
            replayed.DeliveryIds.ToArray());
    }

    [Fact]
    public void An_erasure_answer_is_read_with_its_counts()
    {
        InstallErasureResponse erased = Read<InstallErasureResponse>(
            """{"erased_installs":1,"erased_attributions":2,"erased_sdk_events":37}""");

        Assert.Equal((1, 2, 37), (erased.ErasedInstalls, erased.ErasedAttributions, erased.ErasedSdkEvents));
    }

    [Fact]
    public void An_export_manifest_is_read_with_its_file_names_as_sent()
    {
        TenantExportManifest manifest = Read<TenantExportManifest>(
            """
            {"schema_version":"1.0","tenant_id":"0193a7c2-0000-7000-8000-000000000001","tenant_slug":"acme",
            "generated_at":"2026-12-01T12:00:00+00:00","producer":"Kyberware 1.0.0-a1",
            "counts":{"links.ndjson":12,"audit_log.ndjson":3},"omissions":["api_keys: credential material"]}
            """);

        Assert.Equal("1.0", manifest.SchemaVersion);
        Assert.Equal("acme", manifest.TenantSlug);
        Assert.Equal("Kyberware 1.0.0-a1", manifest.Producer);
        Assert.Equal(12, manifest.Counts["links.ndjson"]);
        Assert.Equal(3, manifest.Counts["audit_log.ndjson"]);
        Assert.Equal(["api_keys: credential material"], manifest.Omissions.ToArray());
    }

    [Fact]
    public void A_change_has_only_the_members_given_and_null_for_a_cleared_one()
    {
        // The server clears a member for null, so a member that the user did not name must not be in the body.
        Assert.Equal("{}", Write(new UpdateLinkRequest()));
        Assert.Equal(
            """{"title":"Autumn","og":{"title":"Sale"},"utm":{},"campaign_id":null,"tags":["q4"],"expires_at":null,"is_active":false}""",
            Write(new UpdateLinkRequest
            {
                Title = Change.To<string?>("Autumn"),
                Og = Change.To<OgMeta?>(new OgMeta { Title = "Sale" }),
                Utm = Change.To<IReadOnlyDictionary<string, string>?>(new Dictionary<string, string>()),
                CampaignId = Change.To<Guid?>(null),
                Tags = Change.To<IReadOnlyList<string>?>(["q4"]),
                ExpiresAt = Change.To<DateTimeOffset?>(null),
                IsActive = Change.To(false),
            }));
        Assert.Equal(
            """{"cert_fingerprints":[],"store_id":""}""",
            Write(new UpdateAppRequest
            {
                CertFingerprints = Change.To<IReadOnlyList<string>?>([]),
                StoreId = Change.To<string?>(string.Empty),
            }));
        Assert.Equal(
            """{"is_default":true,"consent_mode_override":""}""",
            Write(new UpdateDomainRequest { IsDefault = Change.To(true), ConsentModeOverride = Change.To<string?>(string.Empty) }));
    }

    [Fact]
    public void A_workspace_change_sends_only_the_members_given()
    {
        Assert.Equal("""{"name":"Acme"}""", Write(new UpdateTenantRequest { Name = Change.To("Acme") }));
        Assert.Equal("""{"consent_mode":"aggregate_only"}""", Write(new UpdateTenantRequest { ConsentMode = Change.To("aggregate_only") }));
        Assert.Equal("""{"status":"suspended"}""", Write(new UpdateTenantRequest { Status = Change.To("suspended") }));
    }

    [Fact]
    public void A_change_of_the_own_workspace_has_a_name_and_a_consent_mode_and_takes_nothing_else()
    {
        Assert.Equal("""{"name":"Acme"}""", Write(new UpdateOwnTenantRequest { Name = Change.To("Acme") }));
        Assert.Equal("""{"consent_mode":"off"}""", Write(new UpdateOwnTenantRequest { ConsentMode = Change.To("off") }));
        Assert.Throws<JsonException>(() => Read<UpdateOwnTenantRequest>("""{"name":"Acme","status":"suspended"}"""));
        Assert.Throws<JsonException>(() => Read<UpdateOwnTenantRequest>("""{"consentMode":"off"}"""));
    }

    [Fact]
    public void A_triage_decision_and_a_quarantine_reason_use_the_server_s_names()
    {
        Assert.Equal(
            """{"status":"resolved","resolution_note":"Removed the target."}""",
            Write(new TriageDecisionRequest { Status = "resolved", ResolutionNote = "Removed the target." }));
        Assert.Equal("""{"reason":"Phishing page."}""", Write(new QuarantineDecisionRequest { Reason = "Phishing page." }));
    }

    /// <summary>Reads an answer the way the CLI's API client does.</summary>
    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, KyberwareJson.Default)!;

    /// <summary>Writes a request body the way the CLI's API client does.</summary>
    private static string Write<T>(T body) => JsonSerializer.Serialize(body, KyberwareJson.Default);
}
