using System.Collections.ObjectModel;

using Kyberware.Control.Features.Webhooks;
using Kyberware.Control.Infrastructure.OpenApi;
using Kyberware.Control.Workers;
using Kyberware.Domain.Entities;
using Kyberware.Persistence.Repositories;

namespace Kyberware.ContractTests.Webhooks;

/// <summary>
/// The webhook payload contract: one committed JSON Schema per event type, each checked
/// against a sample the product itself renders.
/// </summary>
/// <remarks>
/// <para>
/// A webhook is the only part of this system that runs inside somebody else's process. The receiver
/// is a customer's endpoint, written once against whatever a test delivery happened to contain, and
/// nobody redeploys it when this repository changes. That makes the envelope the most brittle
/// contract in the product and the one least likely to be noticed when it moves.
/// </para>
/// <para>
/// The sample is produced through <see cref="WebhookEventTypes.Render"/> — the same call the outbox
/// makes — rather than hand written, so the envelope's member names, its casing, the timestamp format
/// and the identifier format are the product's own output and not a transcription of it. The
/// <c>data</c> maps are transcribed from the emitters (LinkWriteService, LinkQuarantineService,
/// ResolveInstall, RecordEvents, SendTestWebhook) and are the part a reviewer should check when an
/// emitter changes. The integration tests compare each stored payload with its schema.
/// </para>
/// </remarks>
public sealed class WebhookPayloadContractTests
{
    private static readonly DateTimeOffset Moment = new(2026, 9, 3, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid DeliveryId = new("0192f4f0-1c1a-7c3d-9b2e-4d5a6f7b8c9d");

    /// <summary>The event types with the payload that their emitter builds. The event of a failed check has a test of its own.</summary>
    public static TheoryData<string, Dictionary<string, string>> Samples()
    {
        TheoryData<string, Dictionary<string, string>> data = new();

        // ResolveInstall / RecordEvents BuildAttributionPayloadJson, written by the attribution store.
        data.Add(WebhookEventTypes.AttributionCreated, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["install_id"] = "9f2c1b64-0c3f-4a8e-9c2d-8f4c1f0a77b1",
            ["app_id"] = "3b81d47e-6c25-4f19-8a30-5d7c9e2b4f16",
            ["match_type"] = "install_referrer",
            ["confidence"] = "1.00",
            ["click_id"] = "aB3xK9pQ",
            ["link_id"] = "7286414500000000001",
        });

        // LinkWriteService.Announce.
        data.Add(WebhookEventTypes.LinkCreated, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["link_id"] = "7286414500000000001",
            ["domain_id"] = "5d7c9e2b-4f16-4a8e-9c2d-8f4c1f0a77b1",
            ["slug"] = "summer-sale",
            ["version"] = "1",
        });

        data.Add(WebhookEventTypes.LinkUpdated, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["link_id"] = "7286414500000000001",
            ["domain_id"] = "5d7c9e2b-4f16-4a8e-9c2d-8f4c1f0a77b1",
            ["slug"] = "summer-sale",
            ["version"] = "2",
        });

        // LinkQuarantineService.AnnounceAsync.
        data.Add(WebhookEventTypes.LinkQuarantined, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["link_id"] = "7286414500000000001",
            ["reason"] = "phishing",
            ["decided_at"] = Moment.ToString("O", CultureInfo.InvariantCulture),
        });

        data.Add(WebhookEventTypes.LinkReleased, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["link_id"] = "7286414500000000001",
            ["reason"] = "appeal upheld",
            ["decided_at"] = Moment.ToString("O", CultureInfo.InvariantCulture),
        });

        // SendTestWebhook.
        data.Add(WebhookEventTypes.Test, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["subscription_id"] = "8a30d47e-6c25-4f19-8a30-5d7c9e2b4f16",
            ["message"] = "This is a test delivery produced by the /test endpoint. No event occurred.",
        });

        return data;
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void RenderedPayload_SatisfiesTheCommittedSchemaForItsEventType(
        string eventType,
        Dictionary<string, string> data)
    {
        string payload = WebhookEventTypes.Render(
            eventType,
            DeliveryId,
            Moment,
            new ReadOnlyDictionary<string, string>(data));

        JsonSchemaValidator schema = SchemaFor(eventType);

        IReadOnlyList<SchemaViolation> violations = schema.ValidateJson(payload);

        Assert.True(
            violations.Count == 0,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                 The rendered {eventType} payload does not satisfy its committed schema.

                 {payload}

                 {JsonSchemaValidator.Describe(violations)}
                 """));
    }

    [Fact]
    public void TheEventOfAFailedCheck_SatisfiesItsSchema()
    {
        // The worker itself makes the event here, because its members depend on the checks.
        DomainVerificationResponse response = new()
        {
            DomainId = DeliveryId,
            Host = "link.example.com",
            Ok = false,
            CheckedAt = Moment,
            Checks =
            [
                .. from kind in KnownValues.Members.Single(known => (known.Schema, known.Member) == (typeof(DomainVerificationRecord), "Kind")).Values
                   select new VerificationCheckResult { Kind = kind, Status = "failed", Codes = [kind + ".first", kind + ".second"] },
            ],
        };

        OutboxEvent failure = DomainVerificationWorker.FailureEvent(new LinkDomain { Host = response.Host }, response, takeoverRisk: true, Moment);

        IReadOnlyList<SchemaViolation> violations = SchemaFor(failure.EventType).ValidateJson(failure.PayloadJson);
        Assert.True(violations.Count == 0, failure.PayloadJson + Environment.NewLine + JsonSchemaValidator.Describe(violations));
        Assert.Contains("\"tls_codes\":\"tls.first,tls.second\"", failure.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryDeclaredEventType_HasACommittedSchema()
    {
        // The regression this guards is adding an event type without publishing what it carries: a
        // customer can subscribe to it, and then has to reverse engineer the payload from a live
        // delivery.
        List<string> missing =
            [.. WebhookEventTypes.All.Where(type => !File.Exists(SchemaPath(type)))];

        Assert.True(
            missing.Count == 0,
            "These event types can be subscribed to but publish no payload schema: "
                + string.Join(", ", missing));
    }

    [Fact]
    public void EveryCommittedSchema_BelongsToADeclaredEventType()
    {
        // The other direction. A schema for an event type that no longer exists is documentation for
        // something a customer can never receive.
        List<string> orphaned =
            [.. Directory.EnumerateFiles(RepositoryLayout.ContractsDirectory, "webhook.*.schema.json")
                .Select(Path.GetFileName)
                .Select(name => name!["webhook.".Length..^".schema.json".Length])
                .Where(type => !WebhookEventTypes.IsKnown(type))];

        Assert.True(
            orphaned.Count == 0,
            "These schemas describe event types the product does not declare: " + string.Join(", ", orphaned));
    }

    [Fact]
    public void Envelope_HasExactlyTheFourPublishedMembers()
    {
        string payload = WebhookEventTypes.Render(
            WebhookEventTypes.Test,
            DeliveryId,
            Moment,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "v" });

        const string expected =
            """
            {"event":"webhook.test","id":"0192f4f0-1c1a-7c3d-9b2e-4d5a6f7b8c9d","occurred_at":"2026-09-03T10:00:00+00:00","data":{"k":"v"}}
            """;

        // Literal, because the envelope is published literally and because a receiver written in
        // three languages parses these four names.
        Assert.Equal(expected, payload);
    }

    [Fact]
    public void Envelope_PreservesDataKeysVerbatim()
    {
        // The naming policy renames properties, not dictionary keys. A `data` map whose keys were
        // rewritten would silently rename fields the receiver branches on.
        string payload = WebhookEventTypes.Render(
            WebhookEventTypes.Test,
            DeliveryId,
            Moment,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["campaignId"] = "jesen26" });

        Assert.Contains("\"campaignId\":\"jesen26\"", payload, StringComparison.Ordinal);
    }

    [Fact]
    public void AttributionEventName_IsSpelledTheSameInBothPlacesItIsDeclared()
    {
        // The string exists twice in the product: WebhookEventTypes.AttributionCreated, which the
        // subscription validator checks against, and WebhookEvents.AttributionCreated, which the
        // attribution slice emits with. If the two ever diverge, subscriptions validate against one
        // spelling and deliveries carry the other, and nothing in the compiler notices.
        Assert.Equal(
            WebhookEventTypes.AttributionCreated,
            Kyberware.Control.Features.Attribution.WebhookEvents.AttributionCreated);
    }

    private static string SchemaPath(string eventType) =>
        Path.Combine(RepositoryLayout.ContractsDirectory, "webhook." + eventType + ".schema.json");

    private static JsonSchemaValidator SchemaFor(string eventType) =>
        new(JsonNode.Parse(RepositoryLayout.ReadContract("webhook." + eventType + ".schema.json"))!) { KnowsEverything = true };
}
