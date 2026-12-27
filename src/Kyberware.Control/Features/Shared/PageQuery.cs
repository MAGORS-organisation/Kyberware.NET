using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

using Kyberware.Control.Infrastructure;
using Kyberware.Persistence.Paging;

using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Shared;

/// <summary>The paging parameters, the same for each list.</summary>
/// <param name="Limit">The most items on the page.</param>
/// <param name="Cursor">The <c>next_cursor</c> of the previous page. Absent for the first page.</param>
public readonly record struct PageQuery(
    [FromQuery(Name = "limit"), Range(1, PageLimits.Max), DefaultValue(PageLimits.Default)]
    [Description("The most items on the page.")]
    int? Limit,
    [FromQuery(Name = "cursor")]
    [Description("The next_cursor of the previous page. Leave it out for the first page, and send the same filters with each page.")]
    string? Cursor)
{
    /// <summary>The page to read.</summary>
    internal PageRequest Request => new(Limit ?? PageLimits.Default, Cursor);
}

/// <summary>Helpers of the paged lists.</summary>
internal static class PagingExtensions
{
    /// <summary>Marks the route of a paged list, so that its cursors are checked.</summary>
    /// <param name="builder">The route.</param>
    /// <param name="order">The order of the list.</param>
    /// <returns>The same builder, for chaining.</returns>
    internal static RouteHandlerBuilder WithPaging(this RouteHandlerBuilder builder, IPageOrder order) =>
        builder.WithMetadata(new PagedListMetadata(order)).ProducesProblem(StatusCodes.Status400BadRequest);

    /// <summary>Turns a page of rows into the page of an answer.</summary>
    /// <typeparam name="TRow">The stored type.</typeparam>
    /// <typeparam name="TItem">The type in the answer.</typeparam>
    /// <param name="page">The rows.</param>
    /// <param name="project">Makes an item from a row.</param>
    /// <returns>The page, with the same cursor.</returns>
    internal static PagedResponse<TItem> Map<TRow, TItem>(this PagedResponse<TRow> page, Func<TRow, TItem> project) =>
        new() { Items = [.. page.Items.Select(project)], NextCursor = page.NextCursor };
}
