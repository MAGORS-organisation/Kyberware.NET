using System.Text.RegularExpressions;

using Kyberware.Domain.Routing;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Rendering;
using Kyberware.Edge.Resolution;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kyberware.ContractTests.Released;

/// <summary>
/// The public routes of the edge node with their query parameters and answers, in the form of an OpenAPI document. The edge
/// node does not serve such a document. With this form, the comparison is the same as for the control plane.
/// </summary>
internal static partial class EdgeNodeInterface
{
    /// <summary>Builds the document from the running edge node, from the lists that its code reads, and from the settings that it ships with.</summary>
    internal static JsonObject Build()
    {
        using EdgeNode edge = new();

        return new JsonObject
        {
            ["paths"] = new JsonObject(
                from endpoint in edge.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                let path = PathOf(endpoint.RoutePattern)
                where path.StartsWith("/{slug}", StringComparison.Ordinal) || path.StartsWith("/.well-known/", StringComparison.Ordinal)
                orderby path
                select KeyValuePair.Create<string, JsonNode?>(
                    path,
                    new JsonObject(
                        from method in endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Order(StringComparer.Ordinal)
                        select KeyValuePair.Create<string, JsonNode?>(method.ToLowerInvariant(), Operation(endpoint, path))))),
        };
    }

    private static JsonObject Operation(RouteEndpoint endpoint, string path)
    {
        JsonObject answers = Answers(endpoint);
        IEnumerable<JsonNode> parameters = Declared(endpoint);

        if (path == "/{slug}")
        {
            parameters = ReadOrCopied();

            // The parameters that the edge node adds to the target URL, as the members of this URL.
            answers["302"]!["headers"] = new JsonObject
            {
                ["Location"] = new JsonObject
                {
                    ["required"] = true,
                    ["schema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { [RoutingUrlBuilder.ClickIdParameter] = Text() } },
                },
            };
        }

        return new JsonObject { ["parameters"] = new JsonArray([.. InThePath(endpoint), .. parameters]), ["responses"] = answers };
    }

    /// <summary>The parameters in the path, with the lengths that their constraints permit.</summary>
    private static IEnumerable<JsonNode> InThePath(RouteEndpoint endpoint) =>
        from part in endpoint.RoutePattern.Parameters
        select new JsonObject
        {
            ["name"] = part.Name,
            ["in"] = "path",
            ["required"] = true,
            ["schema"] = new JsonObject(
            [
                KeyValuePair.Create<string, JsonNode?>("type", "string"),
                .. from policy in part.ParameterPolicies
                   let limit = LengthConstraint().Match(policy.Content ?? string.Empty)
                   select limit.Success
                       ? KeyValuePair.Create<string, JsonNode?>($"{limit.Groups[1].Value}Length", int.Parse(limit.Groups[2].Value, CultureInfo.InvariantCulture))
                       : throw new NotSupportedException($"No rule says what {policy.Content} means for a client. Add it to {nameof(EdgeNodeInterface)}."),
            ]),
        };

    /// <summary>The parameters that <c>/{slug}</c> reads from the request itself, and the ones that it copies to the target URL.</summary>
    private static IEnumerable<JsonNode> ReadOrCopied()
    {
        JsonNode shipped = SettingsInterface.Json("src/Kyberware.Edge/appsettings.json")["Kyberware"]!["Edge"]!;

        return
        [
            Query(ConsentSignalReader.ConsentQueryKey, ConsentSignalReader.ConsentAll, ConsentSignalReader.ConsentAnalytics, ConsentSignalReader.ConsentNone),
            Query(ConsentSignalReader.GdprAppliesQueryKey, "0"),
            Query((string)shipped[nameof(EdgeOptions.PreviewQueryKey)]!, (string)shipped[nameof(EdgeOptions.PreviewQueryValue)]!),
            new JsonObject { ["name"] = ConsentSignalReader.GlobalPrivacyControlHeader, ["in"] = "header", ["schema"] = Text("1") },
            .. RoutingUrlBuilder.ForwardableQueryKeys.Except([RoutingUrlBuilder.ClickIdParameter]).Select(name => Query(name)),
        ];
    }

    /// <summary>The query parameters that a handler declares. Their facts are in the lists that the handler reads them with.</summary>
    private static IEnumerable<JsonNode> Declared(RouteEndpoint endpoint) =>
        from parameter in endpoint.Metadata.OfType<IParameterBindingMetadata>()
        where !endpoint.RoutePattern.Parameters.Any(part => part.Name == parameter.Name)
        where parameter.ParameterInfo.ParameterType == typeof(string)
        orderby parameter.Name
        select parameter.Name switch
        {
            "format" => OneOf("format", QrCodeRenderer.Formats.Keys, QrCodeRenderer.DefaultFormat),
            "ecc" => OneOf("ecc", QrCodeRenderer.EccLevels.Keys, QrCodeRenderer.DefaultEcc),
            "logo" => OneOf("logo", QrCodeRenderer.Flags.Keys, QrCodeRenderer.DefaultFlag),
            "size" => new JsonObject
            {
                ["name"] = "size",
                ["in"] = "query",
                ["schema"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = QrCodeRenderer.MinSize,
                    ["maximum"] = QrCodeRenderer.MaxSize,
                    ["default"] = QrCodeRenderer.DefaultSize,
                },
            },
            _ => throw new NotSupportedException($"The edge node reads the new parameter {parameter.Name}. Add its values to {nameof(EdgeNodeInterface)}."),
        };

    /// <summary>A parameter that refuses each value that is not in its list.</summary>
    private static JsonObject OneOf(string name, IEnumerable<string> values, string standard) => new()
    {
        ["name"] = name,
        ["in"] = "query",
        ["schema"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray([.. values.Select(value => (JsonNode)value)]),
            ["default"] = standard,
        },
    };

    /// <summary>The statuses and the media types that the metadata of the route has. The integration tests compare them with real answers.</summary>
    private static JsonObject Answers(RouteEndpoint endpoint) => new(
        from answer in endpoint.Metadata.OfType<IProducesResponseTypeMetadata>()
        group answer by answer.StatusCode into status
        orderby status.Key
        let media = status.SelectMany(answer => answer.ContentTypes).Select(type => KeyValuePair.Create<string, JsonNode?>(type, new JsonObject())).ToArray()
        select KeyValuePair.Create<string, JsonNode?>(
            status.Key.ToString(CultureInfo.InvariantCulture),
            media.Length == 0 ? new JsonObject() : new JsonObject { ["content"] = new JsonObject(media) }));

    private static JsonObject Query(string name, params string[] values) => new() { ["name"] = name, ["in"] = "query", ["schema"] = Text(values) };

    private static JsonObject Text(params string[] values)
    {
        JsonObject schema = new() { ["type"] = "string" };

        if (values.Length > 0)
        {
            schema["examples"] = new JsonArray([.. values.Select(value => (JsonNode)value)]);
        }

        return schema;
    }

    private static string PathOf(RoutePattern pattern) =>
        "/" + string.Join('/', pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part =>
            part is RoutePatternParameterPart parameter ? "{" + parameter.Name + "}" : ((RoutePatternLiteralPart)part).Content))));

    [GeneratedRegex(@"^(min|max)length\(([0-9]+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex LengthConstraint();

    private sealed class EdgeNode : WebApplicationFactory<EdgeOptions>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(RepositoryLayout.FolderOf<EdgeOptions>()).UseEnvironment(Environments.Production);
            builder.UseSetting("ConnectionStrings:Postgres", ControlApiFactory.Settings["ConnectionStrings:Postgres"]);
            builder.UseSetting("Kyberware:Crypto:MasterSecret", ControlApiFactory.Settings["Kyberware:Crypto:MasterSecret"]);
            builder.UseSetting("Logging:LogLevel:Default", "Error");
        }
    }
}
