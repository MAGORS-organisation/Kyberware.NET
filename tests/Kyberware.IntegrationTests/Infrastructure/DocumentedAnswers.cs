using Kyberware.ContractTests.Infrastructure;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>Compares each answer that a test gets from the control plane with the OpenAPI document.</summary>
/// <remarks>
/// The document comes from the metadata of the routes. Only a real answer shows that the metadata is true, for example that a
/// conflict has the members that the document names. Thus each integration test is also a test of the document.
/// </remarks>
internal sealed class DocumentedAnswers : DelegatingHandler
{
    /// <summary>The header in which <see cref="RouteNames"/> says which route answered.</summary>
    internal const string RouteHeader = "x-test-route";

    private const string DocumentFile = "src/Kyberware.Control/openapi/kyberware-control.json";

    /// <summary>The headers that an answer has only when the document says so. It can have others without a word about them.</summary>
    private static readonly string[] Announced = ["Idempotency-Replayed", "Kyberware-Api-Version", "Retry-After"];

    /// <summary>The root of the source tree.</summary>
    internal static readonly string Root = FindRoot();

    private static readonly JsonObject Document = ReadDocument();

    private static readonly JsonSchemaValidator Schemas = new(Document) { KnowsEverything = true };

    /// <summary>The problems of a webhook payload that the control plane stored.</summary>
    /// <param name="eventType">The event type.</param>
    /// <param name="payload">The stored payload.</param>
    internal static IEnumerable<string> ProblemsOfPayload(string eventType, string payload)
    {
        JsonSchemaValidator schema = new(Read($"tests/Kyberware.ContractTests/Contracts/webhook.{eventType}.schema.json")) { KnowsEverything = true };

        return schema.ValidateJson(payload).Select(violation => $"{eventType}: {violation} {payload}");
    }

    /// <summary>The problems of a document that has the form of a schema, for example of one line of a bulk import.</summary>
    /// <param name="schema">The name of the schema in the OpenAPI document.</param>
    /// <param name="json">The document.</param>
    internal static IEnumerable<string> ProblemsOf(string schema, string json) =>
        Schemas.ValidatePart(JsonNode.Parse(json), Schema(schema)).Select(violation => $"{schema}: {violation} {json}");

    /// <summary>A schema of the OpenAPI document.</summary>
    /// <param name="name">Its name, for example <c>CreateLinkRequest</c>.</param>
    internal static JsonObject Schema(string name) => Document["components"]!["schemas"]![name]!.AsObject();

    /// <summary>The routes of the edge node as the last release had them, in the form of an OpenAPI document.</summary>
    internal static JsonObject ReleasedEdgeNode() => Read("tests/Kyberware.ContractTests/Contracts/released/edge.json");

    /// <summary>The operations of the OpenAPI document, for example <c>GET /api/v1/links</c>.</summary>
    internal static IEnumerable<KeyValuePair<string, JsonObject>> Operations() =>
        from path in Document["paths"]!.AsObject()
        from method in path.Value!.AsObject()
        select KeyValuePair.Create($"{method.Key.ToUpperInvariant()} {path.Key}", method.Value!.AsObject());

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);

        if (response.Headers.TryGetValues(RouteHeader, out IEnumerable<string>? names))
        {
            string route = names.Single();
            List<string> problems = await ProblemsOfAsync(route, response, cancellationToken);

            Assert.True(
                problems.Count == 0,
                $"The answer {(int)response.StatusCode} of {route} is not as {DocumentFile} says. Correct the answer, or the metadata of the route:"
                + $"{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        }

        return response;
    }

    private static async Task<List<string>> ProblemsOfAsync(string route, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        // The document names 408 and 500 only in its first text, because each route can have them. It has no 499, because nobody
        // receives it.
        if ((int)response.StatusCode is 408 or 499 or 500)
        {
            return [];
        }

        string[] parts = route.Split(' ');
        string status = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);

        JsonNode? operation = Document["paths"]?[parts[1]]?[parts[0].ToLowerInvariant()];

        if (operation?["responses"]?[status] is not { } described)
        {
            return ["The document does not have this answer."];
        }

        JsonNode answer = Resolved(described);
        List<string> problems = [.. ProblemsOfHeaders(answer["headers"] as JsonObject ?? [], response)];

        if (response.Headers.Contains("Deprecation") != ((bool?)operation["deprecated"] == true))
        {
            problems.Add("Each answer of a deprecated route has the header Deprecation, and no other answer has it.");
        }

        JsonObject content = answer["content"] as JsonObject ?? [];
        string? media = response.Content.Headers.ContentType?.MediaType;

        if (media is null || content[media] is not { } body)
        {
            return media is null && content.Count == 0 ? problems : [.. problems, $"The document does not have the media type {media ?? "(none)"}."];
        }

        // The others are streams or files, and a test can still read them while the server writes.
        if (media == "application/json" || media.EndsWith("+json", StringComparison.Ordinal))
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            problems.AddRange(Schemas.ValidatePart(JsonNode.Parse(text), body["schema"]!).Select(violation => violation.ToString()));
        }

        return problems;
    }

    private static IEnumerable<string> ProblemsOfHeaders(JsonObject described, HttpResponseMessage response)
    {
        foreach (string name in Announced.Where(name => response.Headers.Contains(name) && described[name] is null))
        {
            yield return $"The document does not have the header {name}.";
        }

        foreach ((string name, JsonNode? reference) in described)
        {
            JsonNode header = Resolved(reference!);

            if (!response.Headers.TryGetValues(name, out IEnumerable<string>? values))
            {
                if ((bool?)header["required"] == true)
                {
                    yield return $"The answer has no header {name}.";
                }

                continue;
            }

            string value = values.Single();
            JsonNode typed = (string?)header["schema"]!["type"] == "integer" ? long.Parse(value, CultureInfo.InvariantCulture) : value;

            foreach (SchemaViolation violation in Schemas.ValidatePart(typed, header["schema"]!))
            {
                yield return $"{name}: {violation}";
            }
        }
    }

    private static JsonNode Resolved(JsonNode node) =>
        (string?)node["$ref"] is { } pointer
            ? pointer[2..].Split('/').Aggregate((JsonNode)Document, (at, name) => at[name]!)
            : node;

    private static JsonObject ReadDocument()
    {
        JsonObject document = Read(DocumentFile);
        JsonObject schemas = document["components"]!["schemas"]!.AsObject();

        // A stored rule can have a condition that only a later release knows. The text of the schema says it too.
        schemas["RuleCondition"]!["additionalProperties"] = true;

        // 1.0.0-a3 could store a number that has no name. CampaignsHttpTests makes such a campaign.
        schemas["InterstitialMode"]!["examples"]!.AsArray().Add("9");

        return document;
    }

    private static JsonObject Read(string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(Root, file)))!.AsObject();

    private static string FindRoot()
    {
        DirectoryInfo directory = new(AppContext.BaseDirectory);

        while (!File.Exists(Path.Combine(directory.FullName, "Kyberware.sln")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("The repository root was not found.");
        }

        return directory.FullName;
    }
}

/// <summary>Says in each answer of a service which route made it.</summary>
/// <remarks>An error handler removes the endpoint of a request, so this filter keeps the first one.</remarks>
internal sealed class RouteNames : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, run) =>
        {
            FirstEndpoint endpoint = new();
            context.Features.Set<IEndpointFeature>(endpoint);
            context.Response.OnStarting(() =>
            {
                if (endpoint.First is RouteEndpoint route && route.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>() is null)
                {
                    context.Response.Headers[DocumentedAnswers.RouteHeader] = $"{context.Request.Method} {PathOf(route)}";
                }

                return Task.CompletedTask;
            });

            return run();
        });
        next(app);
    };

    /// <summary>The path as the document writes it: without the type of a parameter.</summary>
    private static string PathOf(RouteEndpoint route) =>
        "/" + string.Join('/', route.RoutePattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(static part => part switch
        {
            RoutePatternParameterPart parameter => $"{{{parameter.Name}}}",
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternSeparatorPart separator => separator.Content,
            _ => throw new NotSupportedException(part.GetType().Name),
        }))));

    private sealed class FirstEndpoint : IEndpointFeature
    {
        private Endpoint? _endpoint;

        internal Endpoint? First { get; private set; }

        public Endpoint? Endpoint
        {
            get => _endpoint;
            set
            {
                _endpoint = value;
                First ??= value;
            }
        }
    }
}
