using System.Text.Json;

namespace Kyberware.Cli.Tests.Http;

/// <summary>
/// The OpenAPI document that the control plane publishes. The management API refuses a path and a query parameter that it
/// does not have, so a command that sends one of them works only against the fake server of the tests.
/// </summary>
internal static class ApiDocument
{
    private const string ManagementApi = "/api/v1/";

    private static readonly List<Operation> Operations = Read();

    /// <summary>Fails when a request to the management API is not in the document.</summary>
    /// <param name="requests">The requests of a command.</param>
    public static void AssertHas(IEnumerable<CapturedRequest> requests)
    {
        foreach (CapturedRequest request in requests)
        {
            // The server can have a base path of its own in front.
            string path = request.Uri.AbsolutePath;
            int start = path.IndexOf(ManagementApi, StringComparison.Ordinal);
            Assert.True(
                start < 0 || Operations.Exists(operation => operation.Accepts(request, path[start..].Split('/'))),
                "The OpenAPI document of the control plane has no such request: " + request.Method + " " + request.Uri.PathAndQuery);
        }
    }

    private static List<Operation> Read()
    {
        using Stream file = typeof(ApiDocument).Assembly.GetManifestResourceStream("kyberware-control.json")
            ?? throw new InvalidOperationException("The OpenAPI document is not in the test assembly.");
        using JsonDocument document = JsonDocument.Parse(file);

        return
        [
            .. from path in document.RootElement.GetProperty("paths").EnumerateObject()
               from method in path.Value.EnumerateObject()
               select new Operation(
                   method.Name,
                   path.Name.Split('/'),
                   method.Value.TryGetProperty("parameters", out JsonElement parameters)
                       ? [.. parameters.EnumerateArray().Select(parameter => Resolve(document.RootElement, parameter)).Where(IsInTheQuery).Select(parameter => parameter.GetProperty("name").GetString()!)]
                       : []),
        ];
    }

    /// <summary>The parameter itself, when several operations share it.</summary>
    private static JsonElement Resolve(JsonElement document, JsonElement parameter) =>
        parameter.TryGetProperty("$ref", out JsonElement pointer)
            ? pointer.GetString()![2..].Split('/').Aggregate(document, (place, name) => place.GetProperty(name))
            : parameter;

    private static bool IsInTheQuery(JsonElement parameter) => parameter.GetProperty("in").ValueEquals("query");

    private sealed record Operation(string Method, string[] Path, HashSet<string> Query)
    {
        /// <summary>Whether the operation has the method, the path and each query parameter of a request.</summary>
        public bool Accepts(CapturedRequest request, string[] path) =>
            string.Equals(Method, request.Method.Method, StringComparison.OrdinalIgnoreCase)
            && Path.Length == path.Length
            && Path.Zip(path).All(part => part.First.StartsWith('{') || part.First == part.Second)
            && request.Uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .All(pair => Query.Contains(Uri.UnescapeDataString(pair.Split('=')[0])));
    }
}
