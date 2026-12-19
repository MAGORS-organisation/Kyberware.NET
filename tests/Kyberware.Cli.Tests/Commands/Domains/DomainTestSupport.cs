using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Domains;

/// <summary>What the tests of the <c>domains</c> commands share: answers, request checks and line helpers.</summary>
internal static class DomainTestSupport
{
    /// <summary>The header every write carries.</summary>
    public const string IdempotencyHeader = "Idempotency-Key";

    /// <summary>The message of <c>AccessDenied.ReadDomains</c>.</summary>
    public const string ReadDomainsMessage = "✗ This API key may not read domains: that needs a key with the domains:read scope.";

    /// <summary>The message of <c>AccessDenied.ChangeDomains</c>.</summary>
    public const string ChangeDomainsMessage =
        "✗ This API key may not change or check domains: that needs an admin or owner key with the domains:read and domains:write scopes.";

    /// <summary>The hint of every refusal.</summary>
    public const string WhoamiHint = "  `kyberware whoami` shows the key in use.";

    /// <summary>The DNS record block of the fixture domain, as the table shows it.</summary>
    public static readonly string[] RecordBlock =
    [
        string.Empty,
        "DNS record",
        "  Name   " + WorkspaceFixtures.TxtHost,
        "  Type   TXT",
        "  Value  " + WorkspaceFixtures.TxtValue,
    ];

    /// <summary>Signs in and answers <c>GET /api/v1/domains</c> with the domains.</summary>
    public static async Task<CliHarness> SignedInAsync(bool interactive, params JsonObject[] domains)
    {
        CliHarness cli = new() { Interactive = interactive };
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(cli, domains);
        return cli;
    }

    /// <summary>Answers a path and method with a 403 framework problem document.</summary>
    public static void Forbid(CliHarness cli, HttpMethod method, string path) =>
        cli.AnswerWith(method, path, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

    /// <summary>Fails unless the request body is the JSON document <paramref name="expected"/> (member order aside).</summary>
    public static void AssertBody(string expected, CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        JsonNode? actual = JsonNode.Parse(request.Body);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), "The body was " + request.Body);
    }

    /// <summary>Fails unless the request carries a fresh <c>Idempotency-Key</c> (a GUID).</summary>
    public static string AssertKey(CapturedRequest request)
    {
        Assert.True(request.Headers.TryGetValue(IdempotencyHeader, out string? key), "The write carries no Idempotency-Key.");
        Assert.True(Guid.TryParseExact(key, "D", out _), "The Idempotency-Key is not a GUID.");
        return key!;
    }

    /// <summary>Fails when a read carried an <c>Idempotency-Key</c>.</summary>
    public static void AssertNoKeyOnReads(CliHarness cli)
    {
        List<CapturedRequest> reads = cli.Requests.Where(request => request.Method == HttpMethod.Get).ToList();
        Assert.All(reads, read => Assert.False(read.Headers.ContainsKey(IdempotencyHeader), "A read carried an Idempotency-Key."));
    }

    /// <summary>The writes the fake server received (every method but GET).</summary>
    public static List<CapturedRequest> Writes(CliHarness cli) =>
        cli.Requests.Where(request => request.Method != HttpMethod.Get).ToList();

    /// <summary>The cells of a table line, split at two or more spaces.</summary>
    public static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The labels of label/value lines (the text before the first two spaces).</summary>
    public static string[] Labels(IEnumerable<string> lines) => lines.Select(line => Cells(line)[0]).ToArray();

    /// <summary>A text with every run of white space made one space, for lines a console may wrap.</summary>
    public static string Flat(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
