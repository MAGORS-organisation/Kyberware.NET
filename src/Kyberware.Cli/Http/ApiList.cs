namespace Kyberware.Cli.Http;

/// <summary>The items of a list that <see cref="KyberwareApiClient.GetListAsync{T}"/> read over its pages.</summary>
/// <typeparam name="T">The type of an item.</typeparam>
/// <param name="Items">The items, in the order of the server.</param>
/// <param name="HasMore">Whether the limit of the caller ended the reading, and the list has more items.</param>
internal sealed record ApiList<T>(IReadOnlyList<T> Items, bool HasMore);
