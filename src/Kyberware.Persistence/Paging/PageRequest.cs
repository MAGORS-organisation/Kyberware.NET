namespace Kyberware.Persistence.Paging;

/// <summary>Which page of a list to read.</summary>
/// <param name="Limit">The most rows on the page.</param>
/// <param name="Cursor">The <c>next_cursor</c> of the previous page, or <see langword="null"/> for the first page.</param>
public readonly record struct PageRequest(int Limit, string? Cursor = null);
