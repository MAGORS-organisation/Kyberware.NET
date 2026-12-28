using System.Text.RegularExpressions;

using Kyberware.ContractTests.Released;
using Kyberware.Domain.Routing;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Resolution;

namespace Kyberware.ContractTests.Routing;

/// <summary>
/// <c>docs/api-stability.md</c> names each query parameter that the edge node reads or copies, because they are a stable
/// interface.
/// </summary>
public sealed partial class EdgeParameterTests
{
    private const string Section = "The edge node has these query parameters:";

    private static readonly string Document = RepositoryLayout.Read("docs/api-stability.md");

    [Fact]
    public void TheDocument_NamesTheParametersThatReachTheTargetUrl()
    {
        // The click identifier is on the list of the code, but the edge node never takes it from the request.
        string[] copied =
            [.. RoutingUrlBuilder.ForwardableQueryKeys.Except([RoutingUrlBuilder.ClickIdParameter]).Order(StringComparer.Ordinal)];
        string[] named =
            [.. NamesInBackticks(CopiedParameters().Match(Document).Groups[1].Value).Order(StringComparer.Ordinal)];

        Assert.True(
            copied.SequenceEqual(named),
            $"""
             docs/api-stability.md must name the parameters of {nameof(RoutingUrlBuilder)}.{nameof(RoutingUrlBuilder.ForwardableQueryKeys)}, below "{Section}":

               the edge node copies: {string.Join(", ", copied)}
               the document names:   {string.Join(", ", named)}
             """);
    }

    [Fact]
    public void TheDocument_NamesTheParametersOfAQrCode_WithTheirValues()
    {
        string line = Document[Document.IndexOf("- `/{slug}/qr` reads ", StringComparison.Ordinal)..];

        Assert.Equal(
            Parameters("/{slug}/qr", "query").Select(parameter => $"{parameter["name"]}: {Facts(parameter["schema"]!)}"),
            NamedParameters().Matches(line[..line.IndexOf("\n- ", StringComparison.Ordinal)])
                .Select(match => $"{match.Groups["name"].Value}: {Values(match.Groups["values"].Value)}")
                .Order(StringComparer.Ordinal));

        static string Facts(JsonNode schema) => schema["enum"] is JsonArray values
            ? $"{string.Join(", ", values)}; default {schema["default"]}"
            : $"{schema["minimum"]} to {schema["maximum"]} pixels; default {schema["default"]}";

        // "`svg` or `png`; default: `svg`" is the list and the default of the contract in words.
        static string Values(string text)
        {
            string[] parts = text.Split("; default: ");
            string standard = parts[1].Trim('`');

            return parts[0].EndsWith("pixels", StringComparison.Ordinal)
                ? $"{parts[0]}; default {standard}"
                : $"{string.Join(", ", NamesInBackticks(parts[0]))}; default {standard}";
        }
    }

    [Fact]
    public void TheDocument_NamesTheParametersThatTheEdgeNodeReads()
    {
        // The contract has the copied parameters without values.
        IEnumerable<string> read =
            from parameter in Parameters("/{slug}", "query")
            let name = (string)parameter["name"]!
            where parameter["schema"]!["examples"] is not null
            from value in parameter["schema"]!["examples"]!.AsArray()
            select name.StartsWith('_') ? $"{name}={value}" : (string)value!;

        Assert.Superset(
            read.Concat(
            [
                ConsentSignalReader.ConsentQueryKey,
                ConsentSignalReader.GdprAppliesQueryKey,
                ConsentSignalReader.GlobalPrivacyControlHeader + ": 1",
            ]).ToHashSet(StringComparer.Ordinal),
            NamesInTheSection());
    }

    private static IEnumerable<JsonNode> Parameters(string path, string place) =>
        EdgeNodeInterface.Build()["paths"]![path]!["get"]!["parameters"]!.AsArray().Select(parameter => parameter!).Where(parameter => (string?)parameter["in"] == place);

    private static HashSet<string> NamesInTheSection()
    {
        string section = Document[Document.IndexOf(Section, StringComparison.Ordinal)..];

        return [.. NamesInBackticks(section[..section.IndexOf("\n## ", StringComparison.Ordinal)])];
    }

    private static IEnumerable<string> NamesInBackticks(string text) =>
        InBackticks().Matches(text).Select(match => match.Groups[1].Value);

    [GeneratedRegex(@"copies these parameters to the target URL: ([^.]+)\.", RegexOptions.CultureInvariant)]
    private static partial Regex CopiedParameters();

    /// <summary>A parameter with its values, for example <c>`format` (`svg` or `png`; default: `svg`)</c>.</summary>
    [GeneratedRegex(@"`(?<name>[a-z]+)`\s+\((?<values>[^)]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex NamedParameters();

    [GeneratedRegex("`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InBackticks();
}
