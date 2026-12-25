using System.Text.RegularExpressions;

using Kyberware.Domain.Routing;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Resolution;

namespace Kyberware.ContractTests.Routing;

/// <summary>
/// <c>docs/api-stability.md</c> names each query parameter that <c>/{slug}</c> of the edge node reads or copies, because
/// they become a stable interface with <c>1.0.0-b1</c>.
/// </summary>
public sealed partial class EdgeParameterTests
{
    private const string Section = "The edge node has these query parameters:";

    private static readonly string Document =
        File.ReadAllText(Path.Combine(RepositoryLayout.Root, "docs", "api-stability.md"));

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
    public void TheDocument_NamesTheParametersThatTheEdgeNodeReads()
    {
        EdgeOptions options = new();
        string section = Document[Document.IndexOf(Section, StringComparison.Ordinal)..];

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
            new HashSet<string>(NamesInBackticks(section[..section.IndexOf("\n## ", StringComparison.Ordinal)])));
    }

    private static IEnumerable<string> NamesInBackticks(string text) =>
        InBackticks().Matches(text).Select(match => match.Groups[1].Value);

    [GeneratedRegex(@"copies these parameters to the target URL: ([^.]+)\.", RegexOptions.CultureInvariant)]
    private static partial Regex CopiedParameters();

    [GeneratedRegex("`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InBackticks();
}
