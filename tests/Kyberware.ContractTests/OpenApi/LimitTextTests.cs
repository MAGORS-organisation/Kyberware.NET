using System.Text.RegularExpressions;

using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Analytics;
using Kyberware.Control.Features.Attribution;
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
        { nameof(RuleAction), "store_url", [TargetUrlPolicy.MaxUrlLength] },
        { nameof(RuleAction), "url", [TargetUrlPolicy.MaxUrlLength] },
    };

    [Theory]
    [MemberData(nameof(Limits))]
    public void TheDescription_HasTheLimitOfTheCode(string schema, string member, double[] limits)
    {
        string text = (string)api.Schemas[schema]!["properties"]![member]!["description"]!;

        Assert.All(limits, limit => Assert.Contains(limit.ToString("N0", CultureInfo.InvariantCulture), Numbers().Matches(text).Select(number => number.Value)));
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

    [GeneratedRegex("([0-9]+) to ([0-9]+) characters", RegexOptions.CultureInvariant)]
    private static partial Regex Lengths();
}
