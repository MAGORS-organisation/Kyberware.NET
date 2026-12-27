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
    public void TheDocument_NamesTheParametersOfAQrCode()
    {
        JsonArray parameters = EdgeNodeInterface.Build()["paths"]!["/{slug}/qr"]!["get"]!["parameters"]!.AsArray();

        Assert.Equal(["ecc", "format", "logo", "size"], parameters.Select(parameter => (string)parameter!["name"]!));
        Assert.Superset(
            parameters.SelectMany(parameter => (parameter!["schema"]!["examples"] as JsonArray ?? []).Select(value => (string)value!).Append((string)parameter["name"]!)).ToHashSet(),
            NamesInTheSection());
    }

    [Fact]
    public void TheDocument_NamesTheParametersThatTheEdgeNodeReads()
    {
        EdgeOptions options = new();

        Assert.Superset(
            new HashSet<string>(
            [
                ConsentSignalReader.ConsentQueryKey,
                ConsentSignalReader.ConsentAll,
                ConsentSignalReader.ConsentAnalytics,
                ConsentSignalReader.ConsentNone,
                ConsentSignalReader.GdprAppliesQueryKey,
                ConsentSignalReader.GlobalPrivacyControlHeader + ": 1",
                options.PreviewQueryKey + "=" + options.PreviewQueryValue,
            ]),
            NamesInTheSection());
    }

    private static HashSet<string> NamesInTheSection()
    {
        string section = Document[Document.IndexOf(Section, StringComparison.Ordinal)..];

        return [.. NamesInBackticks(section[..section.IndexOf("\n## ", StringComparison.Ordinal)])];
    }

    private static IEnumerable<string> NamesInBackticks(string text) =>
        InBackticks().Matches(text).Select(match => match.Groups[1].Value);

    [GeneratedRegex(@"copies these parameters to the target URL: ([^.]+)\.", RegexOptions.CultureInvariant)]
    private static partial Regex CopiedParameters();

    [GeneratedRegex("`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InBackticks();
}
