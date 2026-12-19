using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Rules;

/// <summary>
/// The link with three routing rules the rules command tests work on, and the fake server answers
/// around it: the slug search and the read by id, and a <c>PATCH</c> that stores the rules it was sent.
/// </summary>
internal static class RuleCommandSupport
{
    public const string IosStore = "https://apps.apple.com/app/id123456789";

    public const string PlayStore = "https://play.google.com/store/apps/details?id=com.example.shop";

    /// <summary>The path the slug search goes to.</summary>
    public const string ListPath = "/api/v1/links";

    /// <summary>The path of the registered apps.</summary>
    public const string AppsPath = "/api/v1/apps";

    /// <summary>The header the editor shows above the rules of <see cref="Link"/> at version 3.</summary>
    public static readonly string[] Header =
    [
        "# Routing rules of go.example.com/autumn (link 7319422148110589953, version 3).",
        "# Rules are checked from the top and the first one that matches wins.",
        "# The last rule has no \"when\": it catches every other client.",
        "# Field names are the API's, as in `kyberware links rules show autumn --json`.",
        "# Save and close the editor to apply the rules. Close it without changes to cancel.",
    ];

    /// <summary>
    /// Three rules: <c>ios</c> (platform ios → App Store), <c>android-sk</c> (platform android and
    /// country SK → Google Play) and the default web rule.
    /// </summary>
    public static JsonArray ThreeRules() =>
        new(
            Rule(
                "ios",
                new JsonObject { ["platform"] = new JsonArray((JsonNode?)"ios") },
                new JsonObject { ["action"] = "app_or_store", ["store_url"] = IosStore }),
            Rule(
                "android-sk",
                new JsonObject { ["platform"] = new JsonArray((JsonNode?)"android"), ["country"] = new JsonArray((JsonNode?)"SK") },
                new JsonObject { ["action"] = "app_or_store", ["store_url"] = PlayStore }),
            LinkFixtures.DefaultRule());

    /// <summary>A rule.</summary>
    public static JsonObject Rule(string id, JsonObject? when, JsonObject then)
    {
        JsonObject rule = new() { ["id"] = id };
        if (when is not null)
        {
            rule["when"] = when;
        }

        rule["then"] = then;
        return rule;
    }

    /// <summary>The fixture link with the given rules (by default <see cref="ThreeRules"/>).</summary>
    public static JsonObject Link(JsonArray? rules = null, int version = 3)
    {
        JsonObject link = LinkFixtures.LinkObject(version: version);
        link["routing_rules"] = rules ?? ThreeRules();
        return link;
    }

    /// <summary>
    /// Signs in and answers the slug search with <paramref name="link"/>, and the read by id with
    /// <paramref name="byId"/> (the same link unless given).
    /// </summary>
    public static async Task SeedLinkAsync(CliHarness cli, JsonObject? link = null, JsonObject? byId = null)
    {
        JsonObject resolved = link ?? Link();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, ListPath, HttpStatusCode.OK, LinkFixtures.Page((JsonObject)resolved.DeepClone()));
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, (byId ?? resolved).ToJsonString());
    }

    /// <summary>Answers every <c>PATCH</c> of the link with the link holding the rules it was sent, at a version.</summary>
    public static void EchoPatch(CliHarness cli, int version = 4) =>
        cli.AnswerWith(HttpMethod.Patch, LinkFixtures.LinkPath, _ => Echo(cli, version));

    /// <summary>The answer to the last request, a <c>PATCH</c>: the link with the rules it sent, at a version.</summary>
    public static HttpResponseMessage Echo(CliHarness cli, int version)
    {
        CapturedRequest request = cli.Requests[^1];
        JsonNode body = JsonNode.Parse(request.Body!)!;
        JsonObject link = LinkFixtures.LinkObject(version: version);
        link["routing_rules"] = body["routing_rules"]!.DeepClone();
        return CliHarness.JsonResponse(HttpStatusCode.OK, link.ToJsonString());
    }

    /// <summary>The body of the one <c>PATCH</c> of the link.</summary>
    public static JsonObject PatchBody(CliHarness cli) =>
        JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body!)!.AsObject();

    /// <summary>The bodies of every <c>PATCH</c> of the link, in order.</summary>
    public static List<JsonObject> PatchBodies(CliHarness cli) =>
        cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath).Select(request => JsonNode.Parse(request.Body!)!.AsObject()).ToList();

    /// <summary>The ids of the rules a body sends, in order.</summary>
    public static string[] RuleIds(JsonObject body) =>
        body["routing_rules"]!.AsArray().Select(rule => rule!["id"]!.GetValue<string>()).ToArray();

    /// <summary>The rule of a body with an id.</summary>
    public static JsonNode SentRule(JsonObject body, string id) =>
        body["routing_rules"]!.AsArray().Single(rule => rule!["id"]!.GetValue<string>() == id)!;

    /// <summary>The change note of a body.</summary>
    public static string? Note(JsonObject body) => body["change_note"]?.GetValue<string>();

    /// <summary>Whether two JSON texts or nodes hold the same value, members in any order.</summary>
    public static bool SameJson(JsonNode? expected, JsonNode? actual) => JsonNode.DeepEquals(expected, actual);

    /// <summary>
    /// Output with every run of white space as one space, for sentences that name a temporary path: the
    /// console wraps lines longer than its width at a space, so such a sentence may span lines.
    /// </summary>
    public static string Flat(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The single private temporary directory the run created.</summary>
    public static string TempDirectory(CliHarness cli) => Assert.Single(cli.TempDirectories);

    /// <summary>The rules file in the private temporary directory.</summary>
    public static string TempFile(CliHarness cli) =>
        Path.Combine(TempDirectory(cli), "rules-" + LinkFixtures.LinkId + ".yaml");
}
