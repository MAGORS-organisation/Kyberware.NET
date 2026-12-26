namespace Kyberware.Cli.Http;

/// <summary>The items of a list, read over all its pages.</summary>
/// <typeparam name="T">The type of an item.</typeparam>
/// <param name="Items">The items, in the order of the server.</param>
/// <param name="HasMore">Whether the caller's limit ended the reading and the list has more items.</param>
internal sealed record ApiList<T>(IReadOnlyList<T> Items, bool HasMore);
