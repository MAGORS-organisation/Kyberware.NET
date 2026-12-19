using System.Reflection;
using System.Text.Json.Serialization;

using Kyberware.Control.Features.Shared;

using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>
/// An idempotent endpoint whose success response carries a secret must never keep that response for
/// replay.
/// </summary>
/// <remarks>
/// <para>
/// <c>Idempotency-Key</c> replays a stored response, and the store is a table in PostgreSQL that is
/// kept for the retention window. A credential secret is shown exactly once and is otherwise stored
/// only as a hash, so an endpoint that issues one has to be marked
/// <see cref="IdempotentReplay.NeverReplayOneTimeSecret"/>; otherwise the secret lies in plain text in
/// <c>idempotency_records</c> for a day.
/// </para>
/// <para>
/// The test is driven by the endpoints' own declared response types rather than by a list of routes,
/// so that the next endpoint that returns a secret is caught without anyone remembering to add it.
/// </para>
/// </remarks>
[Collection(ControlApiTests.Name)]
public sealed class OneTimeSecretReplayTests(OpenApiDocumentFixture fixture)
{
    [Fact]
    public void EveryIdempotentEndpointThatReturnsASecret_NeverReplaysIt()
    {
        List<string> returningSecrets = [];
        List<string> replayingSecrets = [];

        foreach (RouteEndpoint endpoint in fixture.Endpoints.OfType<RouteEndpoint>())
        {
            IdempotencyMetadata? idempotency = endpoint.Metadata.GetMetadata<IdempotencyMetadata>();

            if (idempotency is null || !ReturnsASecretOnSuccess(endpoint))
            {
                continue;
            }

            string name = Describe(endpoint);
            returningSecrets.Add(name);

            if (idempotency.Replay != IdempotentReplay.NeverReplayOneTimeSecret)
            {
                replayingSecrets.Add(name);
            }
        }

        Assert.Empty(replayingSecrets);

        // The guard has to have something to guard, or a refactoring that drops the metadata would
        // make it pass vacuously.
        Assert.Contains(returningSecrets, name => name.EndsWith("/api/v1/api-keys/", StringComparison.Ordinal));
        Assert.Contains(returningSecrets, name => name.EndsWith("/sdk-keys", StringComparison.Ordinal));
    }

    [Fact]
    public void TheGuard_FindsASecretWhereverTheResponseTypeHidesIt()
    {
        // The guard is only as good as its search, so the search is tested on its own: a secret in a
        // list, in a paged or wrapping type, or behind a JSON name that differs from the C# name.
        Assert.True(CarriesASecret(typeof(Issued)));
        Assert.True(CarriesASecret(typeof(List<Issued>)));
        Assert.True(CarriesASecret(typeof(Issued[])));
        Assert.True(CarriesASecret(typeof(Page<Issued>)));
        Assert.True(CarriesASecret(typeof(Wrapper)));
        Assert.True(CarriesASecret(typeof(RenamedOnTheWire)));
        Assert.False(CarriesASecret(typeof(Page<Plain>)));
        Assert.False(CarriesASecret(typeof(string)));
    }

    private static bool ReturnsASecretOnSuccess(RouteEndpoint endpoint) =>
        endpoint.Metadata
            .GetOrderedMetadata<IProducesResponseTypeMetadata>()
            .Any(produces => produces.StatusCode is >= 200 and < 300
                             && produces.Type is not null
                             && CarriesASecret(produces.Type));

    /// <summary>
    /// Whether a response type, or anything it contains, has a member named like a secret, by its
    /// C# name or by its JSON name.
    /// </summary>
    private static bool CarriesASecret(Type type) => CarriesASecret(type, []);

    private static bool CarriesASecret(Type type, HashSet<Type> seen)
    {
        if (!seen.Add(type) || type.IsPrimitive || type.IsEnum || type == typeof(string))
        {
            return false;
        }

        if (type.IsArray)
        {
            return CarriesASecret(type.GetElementType()!, seen);
        }

        if (type.IsGenericType && type.GetGenericArguments().Any(argument => CarriesASecret(argument, seen)))
        {
            return true;
        }

        // Framework types (List<T>, Dictionary<K,V>, DateTimeOffset, …) are judged by their type
        // arguments only; their own members (Count, Capacity, Item) say nothing about the payload.
        if (type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return false;
        }

        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            string wireName = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name;

            if (property.Name.Contains("Secret", StringComparison.OrdinalIgnoreCase)
                || wireName.Contains("secret", StringComparison.OrdinalIgnoreCase)
                || CarriesASecret(property.PropertyType, seen))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record Issued(string Id, string Secret);

    private sealed record Plain(string Id, string Name);

    private sealed record Page<T>(IReadOnlyList<T> Items, int Total);

    private sealed record Wrapper(string Tenant, Issued InitialKey);

    private sealed record RenamedOnTheWire(string Id, [property: JsonPropertyName("signing_secret")] string Key);

    private static string Describe(RouteEndpoint endpoint)
    {
        IReadOnlyList<string> methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];

        return string.Join(",", methods) + " " + endpoint.RoutePattern.RawText;
    }
}
