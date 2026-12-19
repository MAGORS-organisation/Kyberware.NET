using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Templates;

/// <summary>Templates, paths and assertions the template command tests share.</summary>
internal static class TemplateTestData
{
    public const string TemplatesPath = "/api/v1/links/templates";

    public const string TemplatePath = TemplatesPath + "/" + LinkFixtures.TemplateId;

    public const string OtherTemplateId = "0193a7c2-0000-7000-8000-00000000c002";

    public const string IosStore = "https://apps.apple.com/app/id123456789";

    /// <summary>
    /// A template with every member set: target URL, deep link path, two UTM parameters, an iOS rule
    /// and the default rule, an Open Graph title and type, and two tags.
    /// </summary>
    public static JsonObject Full()
    {
        JsonObject template = LinkFixtures.TemplateObject();
        template["target_url"] = LinkFixtures.TargetUrl;
        template["deeplink_path"] = "/campaign/autumn";
        template["utm"] = new JsonObject { ["utm_source"] = "newsletter", ["utm_campaign"] = "autumn" };
        template["routing_rules"] = new JsonArray(IosRule(), DefaultRule());
        template["og"] = new JsonObject { ["title"] = "Autumn", ["type"] = "website" };
        template["tags"] = new JsonArray("q4", "sale");
        return template;
    }

    /// <summary>The iOS rule of <see cref="Full"/> as the server writes it.</summary>
    public static JsonObject IosRule() =>
        new()
        {
            ["id"] = "ios",
            ["when"] = new JsonObject { ["platform"] = new JsonArray("ios") },
            ["then"] = new JsonObject { ["action"] = "app_or_store", ["store_url"] = IosStore, ["interstitial"] = "auto" },
        };

    /// <summary>The default rule as the server writes it.</summary>
    public static JsonObject DefaultRule() =>
        new()
        {
            ["id"] = "default",
            ["then"] = new JsonObject { ["action"] = "web", ["url"] = LinkFixtures.TargetUrl, ["interstitial"] = "auto" },
        };

    /// <summary>The request body that recreates a template: the template without its id and creation time.</summary>
    public static JsonObject RequestOf(JsonObject template)
    {
        JsonObject request = template.DeepClone().AsObject();
        _ = request.Remove("id");
        _ = request.Remove("created_at");
        return request;
    }

    /// <summary>Fails unless the body is the expected JSON, ignoring the order of object members.</summary>
    public static void AssertJson(JsonNode expected, string? body)
    {
        Assert.NotNull(body);
        JsonNode? actual = JsonNode.Parse(body);
        Assert.True(
            JsonNode.DeepEquals(expected, actual),
            "Expected " + expected.ToJsonString() + " but the body was " + actual?.ToJsonString() + ".");
    }

    /// <summary>Fails unless the request carried an idempotency key in the GUID form.</summary>
    public static string AssertIdempotencyKey(CapturedRequest request)
    {
        Assert.True(request.Headers.TryGetValue("Idempotency-Key", out string? key), "The write carried no Idempotency-Key.");
        Assert.True(Guid.TryParseExact(key, "D", out _), "The Idempotency-Key is not a GUID.");
        return key!;
    }

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    public static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
