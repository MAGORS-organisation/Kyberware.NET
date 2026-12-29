using System.Text.RegularExpressions;

using Kyberware.ContractTests.Released;
using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Analytics;
using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Features.Links;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;
using Kyberware.Domain.Routing;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>
/// The limits that a client reads only in a description, for example the longest URL of a routing rule: an answer has this
/// schema too, so the schema itself cannot have the limit.
/// </summary>
[Collection(ControlApiTests.Name)]
public sealed partial class LimitTextTests(OpenApiDocumentFixture api)
{
    /// <summary>The members, each with the numbers of the code that its description must have.</summary>
    public static TheoryData<string, string, double[]> Limits() => new()
    {
        { nameof(CreateAbuseReportRequest), "details", [new AbuseOptions().MaxDetailsLength] },
        { nameof(CreateCampaignRequest), "routing_rules", [RoutingRuleValidator.MaxJsonBytes / 1024] },
        { nameof(CreateLinkRequest), "routing_rules", [RoutingRuleValidator.MaxJsonBytes / 1024] },
        { nameof(EventBatchDto), "app_version", [ClippedText.AppVersionLength] },
        { nameof(EventDto), "name", [ClippedText.EventNameLength] },
        { nameof(EventDto), "ts", [RecordEvents.PastTolerance.TotalDays, RecordEvents.FutureTolerance.TotalMinutes] },
        { nameof(OgMeta), "description", [OgMeta.MaxTextLength] },
        { nameof(OgMeta), "image_url", [TargetUrlPolicy.MaxUrlLength] },
        { nameof(OgMeta), "site_name", [OgMeta.MaxTextLength] },
        { nameof(OgMeta), "title", [OgMeta.MaxTextLength] },
        { nameof(OgMeta), "twitter_card", [OgMeta.MaxTextLength] },
        { nameof(OgMeta), "type", [OgMeta.MaxTextLength] },
        { nameof(ResolveRequestDto), "app_version", [ClippedText.AppVersionLength] },
        { nameof(ResolveRequestDto), "claim_code", [ClaimCode.Length] },
        { nameof(ResolveRequestDto), "install_id", [new AttributionOptions().MaxInstallIdLength] },
        { nameof(ResolveRequestDto), "login_key", [LoginKeyHasher.MaxLoginKeyLength] },
        { nameof(ResolveRequestDto), "referrer", [InstallReferrerParser.MaxReferrerLength] },
        { nameof(RuleAction), "deeplink_path", [RoutingRuleValidator.MaxDeeplinkPathLength] },
        { nameof(RuleAction), "referrer_template", [RoutingRuleValidator.MaxReferrerTemplateLength, RoutingUrlBuilder.MaxEncodedReferrerLength] },
        { nameof(RuleAction), "store_url", [TargetUrlPolicy.MaxUrlLength] },
        { nameof(RuleAction), "url", [TargetUrlPolicy.MaxUrlLength] },
        { nameof(UpdateCampaignRequest), "routing_rules", [RoutingRuleValidator.MaxJsonBytes / 1024] },
        { nameof(UpdateLinkRequest), "routing_rules", [RoutingRuleValidator.MaxJsonBytes / 1024] },
    };

    [Theory]
    [MemberData(nameof(Limits))]
    public void TheDescription_HasTheLimitOfTheCode(string schema, string member, double[] limits)
    {
        string text = (string)api.Schemas[schema]!["properties"]![member]!["description"]!;

        Assert.All(limits, limit => Assert.Contains(limit.ToString("N0", CultureInfo.InvariantCulture), Numbers().Matches(text).Select(number => number.Value)));
    }

    /// <summary>
    /// After a release, a limit for a member that has none breaks the clients of the API. So a new member needs its limit in the
    /// release that adds it, or a line in the list with the reason.
    /// </summary>
    [Fact]
    public void EachTextAndEachList_OfARequestToTheManagementApi_HasALimit()
    {
        string[] withoutALimit =
        [
            // The answer has the value, and nobody stores it. The line of the import has a limit.
            "BulkLinkItem.ref",

            // A simulation stores nothing.
            "SimulateRequest.app_version", "SimulateRequest.click_id", "SimulateRequest.country", "SimulateRequest.language",
            "SimulateRequest.os_version", "SimulateRequest.region", "SimulateRequest.user_agent",

            // It is a number.
            "IssueClaimCodeRequest.link_id",

            // Each item is one of a few values, or a domain of the tenant, and it is stored one time.
            "CreateApiKeyRequest.scopes", "CreateAppRequest.domain_ids", "CreateWebhookRequest.event_types", "UpdateAppRequest.domain_ids",

            // Each item has one form.
            "CreateAppRequest.cert_fingerprints[]", "CreateAppRequest.play_signing_fingerprints[]",
            "UpdateAppRequest.cert_fingerprints[]", "UpdateAppRequest.play_signing_fingerprints[]",

            // All rules together have a limit (RoutingRuleValidator.MaxJsonBytes).
            "AbVariant.variant", "RoutingRule.id", "RuleCondition.ab", "RuleCondition.channel", "RuleCondition.country",
            "RuleCondition.country[]", "RuleCondition.language", "RuleCondition.language[]", "RuleCondition.platform",
            "RuleCondition.region", "RuleCondition.region[]", "TimeWindowPredicate.days_of_week_utc", "TimeWindowPredicate.hours_utc",
            "VersionPredicate.eq", "VersionPredicate.gt", "VersionPredicate.gte", "VersionPredicate.lt", "VersionPredicate.lte",
        ];
        HashSet<string> schemas = new(StringComparer.Ordinal);
        Stack<JsonNode> open = new(
            from operation in OpenApiComparison.Operations(api.Document)
            where operation.Key.Contains(" /api/v1/", StringComparison.Ordinal) && operation.Value["requestBody"] is not null
            select operation.Value["requestBody"]!);

        while (open.TryPop(out JsonNode? node))
        {
            foreach (string name in SchemaNames().Matches(node.ToJsonString()).Select(match => match.Groups[1].Value).Where(schemas.Add))
            {
                open.Push(api.Schemas[name]!);
            }
        }

        string[] found =
        [
            .. from schema in schemas
               from member in api.Schemas[schema]!["properties"] as JsonObject ?? []
               from place in Unlimited(member.Value!, $"{schema}.{member.Key}")
               select place,
        ];

        Assert.Equal(withoutALimit.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));

        static IEnumerable<string> Unlimited(JsonNode schema, string place)
        {
            string text = (string?)schema["description"] ?? string.Empty;

            if (IsOf("string") && schema["maxLength"] is null && schema["enum"] is null && schema["examples"] is null && schema["format"] is null && !AtMost().IsMatch(text))
            {
                yield return place;
            }

            if (schema["items"] is { } item)
            {
                foreach (string unlimited in (schema["maxItems"] is null ? [place] : Array.Empty<string>()).Concat(Unlimited(item, place + "[]")))
                {
                    yield return unlimited;
                }
            }

            if (schema["additionalProperties"] is JsonObject value)
            {
                foreach (string unlimited in (schema["maxProperties"] is null || schema["propertyNames"]?["maxLength"] is null ? [place] : Array.Empty<string>()).Concat(Unlimited(value, place + "{}")))
                {
                    yield return unlimited;
                }
            }

            bool IsOf(string type) => schema["type"] is JsonArray types ? types.Any(one => (string?)one == type) : (string?)schema["type"] == type;
        }
    }

    [Fact]
    public void TheTexts_HaveTheLimitsOfABody()
    {
        Assert.Contains(
            $"at most {BodyLimitMiddleware.MaxBytes / (1024 * 1024)} MiB",
            (string?)api.Document["components"]!["responses"]!["RequestEntityTooLarge"]!["description"],
            StringComparison.Ordinal);

        Dictionary<string, JsonObject> operations = OpenApiComparison.Operations(api.Document);

        // The limits of the SDK routes are settings.
        string[] own =
        [
            .. from operation in operations
               let limit = OwnLimit().Match((string?)operation.Value["description"] ?? string.Empty)
               where limit.Success && !operation.Key.Contains(" /v1/", StringComparison.Ordinal)
               select $"{operation.Key}: {limit.Groups[1].Value}",
        ];
        Assert.Equal(
            [
                "POST /abuse-reports: 128 KiB", "POST /api/v1/claim-codes: 32 KiB", "POST /api/v1/links/bulk: 64 MiB", "POST /api/v1/webhooks: 32 KiB",
            ],
            own.Order(StringComparer.Ordinal));

        Assert.Contains(
            BulkCreateLinks.MaxLineLength.ToString("N0", CultureInfo.InvariantCulture),
            Numbers().Matches((string)operations["POST /api/v1/links/bulk"]["description"]!).Select(number => number.Value));
        Assert.All(
            operations.Where(operation => operation.Value["requestBody"] is not null),
            operation => Assert.True(operation.Value["responses"]!["413"] is not null, operation.Key));
    }

    [Fact]
    public void ThePeriodOfEachReport_HasItsLimit()
    {
        string expected = string.Create(
            CultureInfo.InvariantCulture,
            $"Start of the period, at most {AnalyticsQueryBinder.MaxWindowDays} days before the end. Default: {AnalyticsQueryBinder.DefaultWindowDays} days before the end.");
        string[] texts =
        [
            .. from path in api.Document["paths"]!.AsObject()
               where path.Key.StartsWith("/api/v1/analytics/", StringComparison.Ordinal)
               from parameter in path.Value!["get"]!["parameters"]!.AsArray()
               where (string?)parameter!["name"] == "from"
               select (string)parameter["description"]!,
        ];

        Assert.Equal(6, texts.Length);
        Assert.All(texts, text => Assert.Equal(expected, text));
    }

    [Fact]
    public void ALengthInAText_IsTheOneOfTheSchema()
    {
        string[] different =
        [
            .. from schema in api.Schemas
               from member in schema.Value!["properties"] as JsonObject ?? []
               let length = Lengths().Match((string?)member.Value!["description"] ?? string.Empty)
               where length.Success && member.Value["maxLength"] is not null
               where length.Groups[1].Value != member.Value["minLength"]?.ToString() || length.Groups[2].Value != member.Value["maxLength"]!.ToString()
               select $"{schema.Key}.{member.Key}: {length.Value}, but the schema has {member.Value["minLength"]} to {member.Value["maxLength"]}",
        ];

        Assert.Empty(different);
    }

    [GeneratedRegex("[0-9][0-9,]*", RegexOptions.CultureInvariant)]
    private static partial Regex Numbers();

    [GeneratedRegex(@"The body can have at most ([0-9]+ [KM]iB)\.", RegexOptions.CultureInvariant)]
    private static partial Regex OwnLimit();

    [GeneratedRegex("at most [0-9,]+ characters", RegexOptions.CultureInvariant)]
    private static partial Regex AtMost();

    [GeneratedRegex("\"#/components/schemas/([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex SchemaNames();

    [GeneratedRegex("([0-9]+) to ([0-9]+) characters", RegexOptions.CultureInvariant)]
    private static partial Regex Lengths();
}
