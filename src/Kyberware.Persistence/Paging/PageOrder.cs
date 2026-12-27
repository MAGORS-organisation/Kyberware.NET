using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Text.Json;

using Kyberware.Domain.Contracts;

using Microsoft.EntityFrameworkCore.Query;

namespace Kyberware.Persistence.Paging;

/// <summary>The part of a <see cref="PageOrder{TRow}"/> that a request is checked against.</summary>
public interface IPageOrder
{
    /// <summary>Whether a cursor is from this list.</summary>
    /// <param name="cursor">The cursor of the request.</param>
    /// <returns><see langword="true"/> when the list can continue after it.</returns>
    bool Accepts(string cursor);
}

/// <summary>Defines the orders of the paged lists.</summary>
/// <remarks>
/// The last key of an order must be unique in the list. Otherwise rows with an equal key at the end of a page
/// are lost.
/// </remarks>
public static class PageOrder
{
    /// <summary>An order by one unique key, smallest first.</summary>
    /// <typeparam name="TRow">The entity.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="list">The name of the list, which its cursors have.</param>
    /// <param name="key">The key.</param>
    /// <returns>The order.</returns>
    public static PageOrder<TRow> Ascending<TRow, TKey>(string list, Expression<Func<TRow, TKey>> key)
        where TRow : class
        where TKey : IParsable<TKey>, IComparable<TKey> =>
        new(list, descending: false, new PageKey<TRow, TKey>(key));

    /// <summary>An order by two keys, smallest first.</summary>
    /// <typeparam name="TRow">The entity.</typeparam>
    /// <typeparam name="TFirst">The type of the first key.</typeparam>
    /// <typeparam name="TKey">The type of the last key.</typeparam>
    /// <param name="list">The name of the list, which its cursors have.</param>
    /// <param name="first">The first key.</param>
    /// <param name="key">The last key, unique among the rows with an equal first key.</param>
    /// <returns>The order.</returns>
    public static PageOrder<TRow> Ascending<TRow, TFirst, TKey>(
        string list,
        Expression<Func<TRow, TFirst>> first,
        Expression<Func<TRow, TKey>> key)
        where TRow : class
        where TFirst : IParsable<TFirst>, IComparable<TFirst>
        where TKey : IParsable<TKey>, IComparable<TKey> =>
        new(list, descending: false, new PageKey<TRow, TFirst>(first), new PageKey<TRow, TKey>(key));

    /// <summary>An order by one unique key, largest first.</summary>
    /// <typeparam name="TRow">The entity.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="list">The name of the list, which its cursors have.</param>
    /// <param name="key">The key.</param>
    /// <returns>The order.</returns>
    public static PageOrder<TRow> Descending<TRow, TKey>(string list, Expression<Func<TRow, TKey>> key)
        where TRow : class
        where TKey : IParsable<TKey>, IComparable<TKey> =>
        new(list, descending: true, new PageKey<TRow, TKey>(key));

    /// <summary>An order by two keys, largest first.</summary>
    /// <typeparam name="TRow">The entity.</typeparam>
    /// <typeparam name="TFirst">The type of the first key.</typeparam>
    /// <typeparam name="TKey">The type of the last key.</typeparam>
    /// <param name="list">The name of the list, which its cursors have.</param>
    /// <param name="first">The first key.</param>
    /// <param name="key">The last key, unique among the rows with an equal first key.</param>
    /// <returns>The order.</returns>
    public static PageOrder<TRow> Descending<TRow, TFirst, TKey>(
        string list,
        Expression<Func<TRow, TFirst>> first,
        Expression<Func<TRow, TKey>> key)
        where TRow : class
        where TFirst : IParsable<TFirst>, IComparable<TFirst>
        where TKey : IParsable<TKey>, IComparable<TKey> =>
        new(list, descending: true, new PageKey<TRow, TFirst>(first), new PageKey<TRow, TKey>(key));

    /// <summary>Reads one page of a list.</summary>
    /// <typeparam name="TRow">The entity.</typeparam>
    /// <param name="rows">The rows of the list, filtered and without an order.</param>
    /// <param name="order">The order of the list.</param>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page, and the cursor when there is another row.</returns>
    /// <exception cref="ArgumentException">The cursor is not from this list.</exception>
    public static async Task<PagedResponse<TRow>> ToPageAsync<TRow>(
        this IQueryable<TRow> rows,
        PageOrder<TRow> order,
        PageRequest page,
        CancellationToken cancellationToken)
        where TRow : class
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page.Limit);

        return order.Page(await order.Select(rows, page).ToListAsync(cancellationToken), page.Limit);
    }
}

/// <summary>The order of one paged list, and the cursor that goes with it.</summary>
/// <typeparam name="TRow">The entity.</typeparam>
/// <remarks>
/// <para>
/// A page starts after the keys of the last row that the client has, and not at a number of rows. Thus a row that
/// is added or removed between two requests does not move the other rows to a different page, and a later page costs
/// the database no more than the first one.
/// </para>
/// <para>
/// A cursor is the name of the list and these keys, as a JSON array in base64url. It says nothing more than the row
/// that the client already has, and the tenant filter does not depend on it, so it has no signature. Its form is not a
/// part of the API: to change an order, give the list a new name, and an old cursor is refused and not misread.
/// </para>
/// </remarks>
public sealed class PageOrder<TRow> : IPageOrder
    where TRow : class
{
    private readonly string _list;
    private readonly bool _descending;
    private readonly PageKey<TRow>[] _keys;

    internal PageOrder(string list, bool descending, params PageKey<TRow>[] keys)
    {
        _list = list;
        _descending = descending;
        _keys = keys;
    }

    /// <inheritdoc />
    public bool Accepts(string cursor) => TryRead(cursor, out _);

    /// <summary>
    /// The query of one page. It reads one row more than the page has, so that the last page says that it is the last.
    /// </summary>
    /// <param name="rows">The rows of the list.</param>
    /// <param name="page">Which page.</param>
    /// <returns>The query.</returns>
    internal IQueryable<TRow> Select(IQueryable<TRow> rows, PageRequest page)
    {
        if (page.Cursor is not null)
        {
            if (!TryRead(page.Cursor, out Expression[]? after))
            {
                throw new ArgumentException("The cursor is not from the list " + _list + ".", nameof(page));
            }

            rows = rows.Where(After(after));
        }

        IOrderedQueryable<TRow> ordered = _keys[0].Order(rows, _descending);

        for (int i = 1; i < _keys.Length; i++)
        {
            ordered = _keys[i].ThenOrder(ordered, _descending);
        }

        return ordered.Take(page.Limit + 1);
    }

    /// <summary>The page, from the rows of <see cref="Select"/>.</summary>
    /// <param name="read">The rows, and one more when there is one.</param>
    /// <param name="limit">The most rows on the page.</param>
    /// <returns>The page, and the cursor when there is another row.</returns>
    internal PagedResponse<TRow> Page(List<TRow> read, int limit)
    {
        if (read.Count <= limit)
        {
            return new PagedResponse<TRow> { Items = read };
        }

        read.RemoveAt(limit);
        string[] parts = [_list, .. _keys.Select(key => key.Write(read[^1]))];

        return new PagedResponse<TRow>
        {
            Items = read,
            NextCursor = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(parts)),
        };
    }

    private bool TryRead(string cursor, [NotNullWhen(true)] out Expression[]? after)
    {
        after = null;
        string?[]? parts;

        try
        {
            parts = JsonSerializer.Deserialize<string?[]>(Base64Url.DecodeFromChars(cursor));
        }
        catch (Exception malformed) when (malformed is FormatException or JsonException)
        {
            return false;
        }

        if (parts is null || parts.Length != _keys.Length + 1 || parts[0] != _list)
        {
            return false;
        }

        Expression[] values = new Expression[_keys.Length];

        for (int i = 0; i < _keys.Length; i++)
        {
            if (parts[i + 1] is not { } text || !_keys[i].TryRead(text, out Expression? value))
            {
                return false;
            }

            values[i] = value;
        }

        after = values;
        return true;
    }

    /// <summary>The rows after the given keys.</summary>
    /// <remarks>
    /// <c>first &lt;= a AND (first &lt; a OR last &lt; b)</c>, and not <c>first &lt; a OR (first = a AND last &lt; b)</c>:
    /// the two are the same, but only the first one lets an index start at the row. With the second one, the
    /// database reads all rows of the pages before.
    /// </remarks>
    private Expression<Func<TRow, bool>> After(Expression[] values)
    {
        ParameterExpression row = Expression.Parameter(typeof(TRow), "row");
        ExpressionType past = _descending ? ExpressionType.LessThan : ExpressionType.GreaterThan;
        Expression condition = _keys[^1].Compare(row, past, values[^1]);

        if (_keys.Length == 2)
        {
            ExpressionType from = _descending ? ExpressionType.LessThanOrEqual : ExpressionType.GreaterThanOrEqual;
            condition = Expression.AndAlso(
                _keys[0].Compare(row, from, values[0]),
                Expression.OrElse(_keys[0].Compare(row, past, values[0]), condition));
        }

        return Expression.Lambda<Func<TRow, bool>>(condition, row);
    }
}

/// <summary>One key of an order.</summary>
/// <typeparam name="TRow">The entity.</typeparam>
internal abstract class PageKey<TRow>
    where TRow : class
{
    internal abstract IOrderedQueryable<TRow> Order(IQueryable<TRow> rows, bool descending);

    internal abstract IOrderedQueryable<TRow> ThenOrder(IOrderedQueryable<TRow> rows, bool descending);

    internal abstract Expression Compare(ParameterExpression row, ExpressionType comparison, Expression value);

    internal abstract string Write(TRow row);

    internal abstract bool TryRead(string text, [NotNullWhen(true)] out Expression? value);
}

/// <summary>One key of an order.</summary>
/// <typeparam name="TRow">The entity.</typeparam>
/// <typeparam name="TKey">The type of the key.</typeparam>
internal sealed class PageKey<TRow, TKey> : PageKey<TRow>
    where TRow : class
    where TKey : IParsable<TKey>, IComparable<TKey>
{
    private readonly Expression<Func<TRow, TKey>> _key;
    private readonly Func<TRow, TKey> _read;

    internal PageKey(Expression<Func<TRow, TKey>> key)
    {
        _key = key;
        _read = key.Compile();
    }

    internal override IOrderedQueryable<TRow> Order(IQueryable<TRow> rows, bool descending) =>
        descending ? rows.OrderByDescending(_key) : rows.OrderBy(_key);

    internal override IOrderedQueryable<TRow> ThenOrder(IOrderedQueryable<TRow> rows, bool descending) =>
        descending ? rows.ThenByDescending(_key) : rows.ThenBy(_key);

    internal override Expression Compare(ParameterExpression row, ExpressionType comparison, Expression value)
    {
        Expression key = ReplacingExpressionVisitor.Replace(_key.Parameters[0], row, _key.Body);

        // A text has no operator. The database compares both with its own operator.
        return typeof(TKey) == typeof(string)
            ? Expression.MakeBinary(
                comparison,
                Expression.Call(typeof(string), nameof(string.Compare), null, key, value),
                Expression.Constant(0))
            : Expression.MakeBinary(comparison, key, value);
    }

    internal override string Write(TRow row) => Text(_read(row));

    /// <remarks>
    /// Only the text that <see cref="Write"/> makes is a key. The database refuses two other texts, and the request would
    /// end with an error of the server: a time that is not in UTC, and a text with the character U+0000.
    /// </remarks>
    internal override bool TryRead(string text, [NotNullWhen(true)] out Expression? value)
    {
        if (!TKey.TryParse(text, CultureInfo.InvariantCulture, out TKey? parsed)
            || Text(parsed) != text
            || text.Contains('\0', StringComparison.Ordinal))
        {
            value = null;
            return false;
        }

        // A captured variable is a parameter of the SQL statement. A constant would be a part of its text.
        Expression<Func<TKey>> captured = () => parsed;
        value = captured.Body;
        return true;
    }

    private static string Text(TKey key) => key switch
    {
        DateTimeOffset time => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        IFormattable value => value.ToString(null, CultureInfo.InvariantCulture),
        _ => key.ToString() ?? string.Empty,
    };
}
