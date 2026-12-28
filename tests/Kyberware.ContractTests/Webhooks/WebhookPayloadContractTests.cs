using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Features.Links;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Control.Infrastructure.OpenApi;
using Kyberware.Control.Workers;
using Kyberware.Domain.Attribution;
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
/// Each sample comes from the code that sends the event, and it has each member that this code can write. So a member that the
/// code does not write anymore fails here, also an optional one: no receiver would notice before it needs the member. The
/// integration tests compare each stored payload with its schema.
/// </para>
/// </remarks>
public sealed class WebhookPayloadContractTests
{
    private static readonly DateTimeOffset Moment = new(2026, 9, 3, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid DeliveryId = new("0192f4f0-1c1a-7c3d-9b2e-4d5a6f7b8c9d");

    private static readonly Link Link = new() { Id = 7286414500000000001, DomainId = DeliveryId, Slug = "summer-sale", Version = 2 };

    /// <summary>The payload of each event type with all its members.</summary>
    public static TheoryData<string, string> Payloads() => new()
    {
        { WebhookEventTypes.AttributionCreated, Attribution(MatchTypeNames.InstallReferrer, "aB3xK9pQ") },
        { WebhookEventTypes.LinkCreated, LinkWriteService.Announce(WebhookEventTypes.LinkCreated, Link, Moment).PayloadJson },
        { WebhookEventTypes.LinkUpdated, LinkWriteService.Announce(WebhookEventTypes.LinkUpdated, Link, Moment).PayloadJson },
        { WebhookEventTypes.LinkQuarantined, LinkQuarantineService.Announce(WebhookEventTypes.LinkQuarantined, Link, "phishing", Moment).PayloadJson },
        { WebhookEventTypes.LinkReleased, LinkQuarantineService.Announce(WebhookEventTypes.LinkReleased, Link, "appeal upheld", Moment).PayloadJson },
        { WebhookEventTypes.DomainVerificationFailed, FailedVerification() },
        { WebhookEventTypes.Test, SendTestWebhook.Render(DeliveryId, Moment) },
    };

    [Theory]
    [MemberData(nameof(Payloads))]
    public void ThePayload_HasEachMemberOfItsSchema_AndNoOther(string eventType, string payload)
    {
        IReadOnlyList<SchemaViolation> violations = SchemaFor(eventType).ValidateJson(payload);
        Assert.True(violations.Count == 0, payload + Environment.NewLine + JsonSchemaValidator.Describe(violations));

        JsonNode schema = JsonNode.Parse(RepositoryLayout.ReadContract($"webhook.{eventType}.schema.json"))!;
        Assert.Equal(
            Names(schema["properties"]!["data"]!["properties"]!),
            Names(JsonNode.Parse(payload)!["data"]!));

        static IEnumerable<string> Names(JsonNode members) => members.AsObject().Select(member => member.Key).Order(StringComparer.Ordinal);
    }

    [Fact]
    public void EachEventType_HasASample() =>
        Assert.Equal(
            WebhookEventTypes.All.Order(StringComparer.Ordinal),
            Payloads().Select(sample => sample.Data.Item1).Order(StringComparer.Ordinal));

    [Fact]
    public void ADirectOpen_HasNoClick()
    {
        // The operating system opened the application without a visit of the edge node. A receiver must not take this event
        // for one without a match.
        string payload = Attribution(MatchTypeNames.DirectOpen, clickId: null);

        Assert.Empty(SchemaFor(WebhookEventTypes.AttributionCreated).ValidateJson(payload));
        Assert.DoesNotContain("click_id", payload, StringComparison.Ordinal);
        Assert.Contains("\"link_id\":\"7286414500000000001\"", payload, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMatchTypesOfAnAttribution_AreTheOnesOfAMatch() =>
        // Without a match, there is no event.
        Assert.Equal(
            KnownValues.Members.Single(known => (known.Schema, known.Member) == (typeof(ResolveResponseDto), nameof(ResolveResponseDto.MatchType))).Values
                .Where(value => value != MatchTypeNames.None).Order(StringComparer.Ordinal),
            JsonNode.Parse(RepositoryLayout.ReadContract("webhook.attribution.created.schema.json"))!["properties"]!["data"]!["properties"]!["match_type"]!["examples"]!
                .AsArray().Select(value => (string)value!).Order(StringComparer.Ordinal));

    private static string Attribution(string matchType, string? clickId) => WebhookEvents.Render(
        new AttributionRecord { Id = DeliveryId, ClickId = clickId, LinkId = Link.Id, MatchType = matchType, Confidence = 1m, MatchedAt = Moment },
        "9f2c1b64-0c3f-4a8e-9c2d-8f4c1f0a77b1",
        DeliveryId);

    /// <summary>The event of a domain with a code for each check.</summary>
    private static string FailedVerification()
    {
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
        string payload = DomainVerificationWorker.FailureEvent(new LinkDomain { Host = response.Host }, response, takeoverRisk: true, Moment).PayloadJson;

        Assert.Contains("\"tls_codes\":\"tls.first,tls.second\"", payload, StringComparison.Ordinal);

        return payload;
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
            WebhookEvents.AttributionCreated);
    }

    private static string SchemaPath(string eventType) =>
        Path.Combine(RepositoryLayout.ContractsDirectory, "webhook." + eventType + ".schema.json");

    private static JsonSchemaValidator SchemaFor(string eventType) =>
        new(JsonNode.Parse(RepositoryLayout.ReadContract("webhook." + eventType + ".schema.json"))!) { KnowsEverything = true };
}
