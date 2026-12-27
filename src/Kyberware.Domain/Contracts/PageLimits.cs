namespace Kyberware.Domain.Contracts;

/// <summary>The size of a page of each list of the management API.</summary>
/// <remarks>
/// Constants and not settings: a client must know them, and the OpenAPI document publishes them.
/// </remarks>
public static class PageLimits
{
    /// <summary>The items on a page when the request has no <c>limit</c>.</summary>
    public const int Default = 50;

    /// <summary>The most items that a request can ask for.</summary>
    public const int Max = 200;
}
