namespace Kyberware.Control.Infrastructure;

/// <summary>What all routes of the management API have in common.</summary>
internal static class ManagementApi
{
    /// <summary>The path of the management API.</summary>
    internal const string Path = "/api/v1";

    /// <summary>Whether a request is for the management API.</summary>
    /// <param name="request">The request.</param>
    /// <returns><see langword="true"/> for a path below <see cref="Path"/>.</returns>
    internal static bool Owns(HttpRequest request) =>
        request.Path.StartsWithSegments(Path, StringComparison.OrdinalIgnoreCase);
}
