using System.Net;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.ContractTests.Infrastructure;

/// <summary>
/// Boots the control plane once for the whole assembly and holds the document it publishes.
/// </summary>
/// <remarks>
/// The document is read from the running host at <c>/openapi/v1.json</c>, because this is what a client developer gets.
/// The committed copy must be equal to it.
/// </remarks>
public sealed class OpenApiDocumentFixture : IAsyncLifetime
{
    private ControlApiFactory? _factory;

    /// <summary>Path the document is served from.</summary>
    public const string DocumentPath = "/openapi/v1.json";

    /// <summary>The document as served, unmodified.</summary>
    public JsonObject Document { get; private set; } = [];

    /// <summary>The schemas of <see cref="Document"/>, by their names.</summary>
    public JsonObject Schemas => Document["components"]!["schemas"]!.AsObject();

    /// <summary>Every endpoint the booted host routes, with its metadata.</summary>
    public IReadOnlyList<Endpoint> Endpoints { get; private set; } = [];

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        _factory = new ControlApiFactory();

        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri(DocumentPath, UriKind.Relative),
            TestContext.Current.CancellationToken);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException(
                "The control plane did not serve its OpenAPI document; it answered " +
                ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + ".");
        }

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Document = JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidOperationException("The published OpenAPI document is not a JSON object.");

        Endpoints = [.. _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints];
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _factory?.Dispose();
        _factory = null;

        return ValueTask.CompletedTask;
    }
}

/// <summary>Marks the tests that share the booted control plane.</summary>
[CollectionDefinition(Name)]
public sealed class ControlApiTests : ICollectionFixture<OpenApiDocumentFixture>
{
    /// <summary>Name of the collection.</summary>
    public const string Name = "control-api";
}
