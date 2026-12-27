using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Keys;

/// <summary>Values and checks the tests of the <c>kyberware keys</c> commands share.</summary>
internal static class KeyTestSupport
{
    /// <summary>The path of the key list and of key creation.</summary>
    public const string KeysPath = WorkspaceFixtures.ApiKeysPath;

    /// <summary>The query of a key list without revoked keys.</summary>
    public const string ListQuery = "?limit=200";

    /// <summary>The query of a key list with revoked keys.</summary>
    public const string IncludeRevokedQuery = "?include_revoked=true&limit=200";

    /// <summary>The hint of every refusal.</summary>
    public const string WhoamiHint = "  `kyberware whoami` shows the key in use.";

    /// <summary>A whole key whose prefix is <see cref="WorkspaceFixtures.EditorPrefix"/>; its secret part must never be printed.</summary>
    public const string WholeEditorKey = "kyberware_" + WorkspaceFixtures.EditorPrefix + "_" + WholeKeySecretPart;

    /// <summary>The secret part of <see cref="WholeEditorKey"/> (43 characters).</summary>
    public const string WholeKeySecretPart = "wHoLeKeY0123456789wHoLeKeY0123456789wHoLeKe";

    /// <summary>The start of <see cref="WholeEditorKey"/> with a secret part of 20 characters: part of a key.</summary>
    public const string PartialEditorKey = "kyberware_" + WorkspaceFixtures.EditorPrefix + "_wHoLeKeY0123456789wH";

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    public static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Lines a console may have wrapped (a terminal wraps at its width; a redirected stream never does),
    /// joined with single spaces, each line trimmed.
    /// </summary>
    public static string Flat(IEnumerable<string> lines) =>
        string.Join(' ', lines.Select(line => line.Trim()).Where(line => line.Length > 0));

    /// <summary>Asserts that a write carried an <c>Idempotency-Key</c> in the <c>D</c> format and returns it.</summary>
    public static string AssertIdempotencyKey(CapturedRequest request)
    {
        Assert.True(request.Headers.TryGetValue("Idempotency-Key", out string? key), "The write carried no Idempotency-Key.");
        Assert.True(Guid.TryParseExact(key, "D", out _), "The Idempotency-Key is not a GUID.");
        return key!;
    }

    /// <summary>Asserts that a read carried no <c>Idempotency-Key</c>.</summary>
    public static void AssertNoIdempotencyKey(CapturedRequest request) =>
        Assert.False(request.Headers.ContainsKey("Idempotency-Key"), "A read carried an Idempotency-Key.");

    /// <summary>Answers the key list with a 403, as the server does for a key without <c>keys:read</c>.</summary>
    public static void RefuseKeyList(CliHarness cli) =>
        cli.AnswerWith(HttpMethod.Get, KeysPath, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

    /// <summary>The verbose line of a refused request.</summary>
    public static string RefusedLine(string method, string path) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"  The server answered {method} {path} with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).");

    /// <summary>The body of a captured request as a JSON object.</summary>
    public static JsonObject Body(CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        return Assert.IsType<JsonObject>(JsonNode.Parse(request.Body));
    }

    /// <summary>
    /// Every file of the configuration directory with its content, to show that a command wrote none of
    /// them.
    /// </summary>
    public static Dictionary<string, string> ConfigFiles(CliHarness cli)
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal);
        if (!Directory.Exists(cli.ConfigDirectory))
        {
            return files;
        }

        foreach (string file in Directory.EnumerateFiles(cli.ConfigDirectory, "*", SearchOption.AllDirectories))
        {
            files[Path.GetRelativePath(cli.ConfigDirectory, file)] = File.ReadAllText(file);
        }

        Assert.Contains(ConfigStore.FileName, files.Keys);
        return files;
    }
}
