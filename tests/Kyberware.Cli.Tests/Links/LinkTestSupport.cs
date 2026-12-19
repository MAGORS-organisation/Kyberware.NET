using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Links;

/// <summary>Builds the context, API client and links the link services work with, against a harness's fake server.</summary>
internal static class LinkTestSupport
{
    /// <summary>Signs the default profile in and returns a context of the command line and its API client.</summary>
    public static async Task<(CliContext Context, KyberwareApiClient Api)> SignedInAsync(CliHarness cli, params string[] args)
    {
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext(args);
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        return (context, context.CreateApiClient(profile));
    }

    /// <summary>The query string of a captured request without the leading question mark.</summary>
    public static string Query(CapturedRequest request) => request.Uri.Query.TrimStart('?');

    /// <summary>The fixture link, changed by <paramref name="change"/>, read the way the client reads it.</summary>
    public static LinkResponse Link(Action<JsonObject>? change = null)
    {
        JsonObject link = LinkFixtures.LinkObject();
        change?.Invoke(link);
        return JsonSerializer.Deserialize<LinkResponse>(link.ToJsonString(), KyberwareJson.Default)!;
    }
}
