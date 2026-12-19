using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kyberware.Cli.Output;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Reads and writes the routing-rules document (§3.1): <c>rules:</c> with the API's wire names, so
/// the YAML the CLI writes is the JSON of <c>--json</c> in another notation.
/// </summary>
/// <remarks>
/// <para>
/// Writing serializes a <see cref="RulesDocument"/> with <see cref="KyberwareJson.Default"/>, drops
/// <c>then.interstitial</c> when it is <c>auto</c> (the default when reading, so nothing is lost)
/// and emits block-style YAML with the hand-written <see cref="YamlEmitter"/>.
/// </para>
/// <para>
/// Reading uses only YamlDotNet's low-level parser (<see cref="RulesYamlTree"/>), checks the shape
/// (<see cref="RulesShapeReader"/>) and deserializes the result with
/// <see cref="KyberwareJson.Default"/> into the server's own <see cref="RoutingRule"/> records. It
/// never throws for user input: everything wrong with the text is a <see cref="RuleProblem"/>.
/// </para>
/// </remarks>
internal static class RulesYaml
{
    /// <summary>The largest document read, in UTF-8 bytes (1 MiB).</summary>
    public const int MaxDocumentBytes = 1024 * 1024;

    /// <summary>The message for a document over <see cref="MaxDocumentBytes"/>.</summary>
    public const string TooLargeMessage = "The file is larger than 1 MiB.";

    /// <summary>The value of <c>then.interstitial</c> that is left out when writing.</summary>
    private const string DefaultInterstitial = "auto";

    /// <summary>The byte order mark, U+FEFF, which may start a decoded file.</summary>
    private const char ByteOrderMark = (char)0xFEFF;

    /// <summary>Writes rules as a YAML document with comment lines on top.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="headerLines">
    /// The comment lines, without <c>#</c>; each is written as <c># line</c> with control characters
    /// replaced, so that no line break in a value can end the comment.
    /// </param>
    /// <returns>The document; every line ends with <c>\n</c>.</returns>
    public static string Write(IReadOnlyList<RoutingRule> rules, IReadOnlyList<string> headerLines)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(headerLines);

        StringBuilder builder = new();
        foreach (string header in headerLines)
        {
            foreach (string line in TerminalText.SplitLines(header))
            {
                builder.Append('#');
                if (line.Length > 0)
                {
                    builder.Append(' ').Append(TerminalText.Sanitize(line));
                }

                builder.Append('\n');
            }
        }

        builder.Append(YamlEmitter.Emit(ToDocumentElement(rules)));
        return builder.ToString();
    }

    /// <summary>
    /// The rules document as JSON, <c>{"rules": [...]}</c> without <c>interstitial: auto</c>: what
    /// <c>links rules show</c> prints in json and yaml, so that the output can be applied again.
    /// </summary>
    /// <param name="rules">The rules.</param>
    /// <returns>The document.</returns>
    public static JsonElement ToDocumentElement(IReadOnlyList<RoutingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        JsonNode? document = JsonSerializer.SerializeToNode(new RulesDocument { Rules = rules }, KyberwareJson.Default);
        if (document?[RulesSchema.RulesKey] is JsonArray list)
        {
            foreach (JsonNode? rule in list)
            {
                if (rule is JsonObject { } ruleObject
                    && ruleObject["then"] is JsonObject then
                    && then["interstitial"] is JsonValue mode
                    && mode.TryGetValue(out string? text)
                    && string.Equals(text, DefaultInterstitial, StringComparison.Ordinal))
                {
                    then.Remove("interstitial");
                }
            }
        }

        return JsonSerializer.SerializeToElement(document, KyberwareJson.Default);
    }

    /// <summary>Reads a rules document written in YAML or JSON.</summary>
    /// <param name="text">
    /// The text: a mapping with the single key <c>rules</c>, or a bare list of rules. A leading byte
    /// order mark is ignored.
    /// </param>
    /// <returns>The rules, or the problems that keep them from being read.</returns>
    public static RulesParseResult Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (Encoding.UTF8.GetByteCount(text) > MaxDocumentBytes)
        {
            return Failed(
                new RuleProblem(RulesSchema.RulesKey, TooLargeMessage, null, null, RuleProblemSource.Syntax),
                RulesSourceMap.Empty);
        }

        if (text.Length > 0 && text[0] == ByteOrderMark)
        {
            text = text[1..];
        }

        List<RuleProblem> problems = [];
        RulesYamlNode? root = RulesYamlTree.Build(text, problems);
        if (problems.Count > 0)
        {
            return new RulesParseResult(null, problems, RulesSourceMap.Empty, false);
        }

        if (root is null || root.IsNull)
        {
            return new RulesParseResult([], [], RulesSourceMap.Empty, true);
        }

        Dictionary<string, (int Line, int Column)> positions = new(StringComparer.Ordinal);
        JsonArray? list = RulesShapeReader.Read(root, problems, positions);
        RulesSourceMap map = new(positions);
        if (problems.Count > 0 || list is null)
        {
            // A missing field is found after the fields of its mapping, but is reported where the mapping starts.
            return new RulesParseResult(null, RuleProblemFormatter.Sort(problems), map, false);
        }

        RoutingRule[]? rules;
        try
        {
            rules = JsonSerializer.Deserialize<RoutingRule[]>(list, KyberwareJson.Default);
        }
        catch (JsonException exception)
        {
            (int Line, int Column)? position = map.Find(RulesSchema.RulesKey);
            return Failed(
                new RuleProblem(
                    RulesSchema.RulesKey,
                    "The rules could not be read: " + exception.Message,
                    position?.Line,
                    position?.Column,
                    RuleProblemSource.Shape),
                map);
        }

        return new RulesParseResult(rules ?? [], [], map, false);
    }

    /// <summary>A result with one problem and no rules.</summary>
    /// <param name="problem">The problem.</param>
    /// <param name="map">The source map built so far.</param>
    /// <returns>The result.</returns>
    private static RulesParseResult Failed(RuleProblem problem, RulesSourceMap map) => new(null, [problem], map, false);
}
