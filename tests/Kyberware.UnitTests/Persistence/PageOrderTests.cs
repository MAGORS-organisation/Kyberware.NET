using System.Buffers.Text;
using System.Text.Json;

using Kyberware.Domain.Contracts;
using Kyberware.Persistence;
using Kyberware.Persistence.Paging;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// The pages of a list: each row is on exactly one page, the last page says that it is the last, and a cursor that is
/// not from the list is refused.
/// </summary>
public sealed class PageOrderTests
{
    private const string First = "2026-12-26T12:00:00.0000000+00:00";

    private static readonly DateTimeOffset Noon = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Rows 2, 3 and 4 have an equal first key, as the deliveries of one event have.</summary>
    private static readonly Row[] Rows =
    [
        new(4, Noon.AddMicroseconds(1), "d.example"),
        new(1, Noon, "a.example"),
        new(5, Noon.AddMicroseconds(2), "e.example"),
        new(3, Noon.AddMicroseconds(1), "c.example"),
        new(2, Noon.AddMicroseconds(1), "b.example"),
    ];

    private static readonly Dictionary<string, PageOrder<Row>> Orders = new(StringComparer.Ordinal)
    {
        ["number, smallest first"] = PageOrder.Ascending("rows", (Row row) => row.Id),
        ["number, largest first"] = PageOrder.Descending("rows", (Row row) => row.Id),
        ["text, smallest first"] = PageOrder.Ascending("rows", (Row row) => row.Host),
        ["text, largest first"] = PageOrder.Descending("rows", (Row row) => row.Host),
        ["time and number, smallest first"] = PageOrder.Ascending("rows", (Row row) => row.At, row => row.Id),
        ["time and number, largest first"] = PageOrder.Descending("rows", (Row row) => row.At, row => row.Id),
    };

    public static TheoryData<string> NamesOfTheOrders => [.. Orders.Keys];

    [Theory]
    [MemberData(nameof(NamesOfTheOrders))]
    public void APage_StartsAfterTheRowOfTheCursor(string name)
    {
        long[] expected = name.EndsWith("smallest first", StringComparison.Ordinal) ? [1, 2, 3, 4, 5] : [5, 4, 3, 2, 1];

        for (int limit = 1; limit <= Rows.Length + 1; limit++)
        {
            List<PagedResponse<Row>> pages = PagesOf(Orders[name], limit);

            Assert.Equal(expected, pages.SelectMany(page => page.Items).Select(row => row.Id));
            Assert.All(pages.SkipLast(1), page => Assert.Equal(limit, page.Items.Count));
        }
    }

    [Fact]
    public void TheLastPage_HasNoCursor_AlsoWhenItIsFull()
    {
        PageOrder<Row> order = Orders["time and number, smallest first"];

        // Five rows with one, or five, on a page: the last page is full, and an empty page after it would say nothing.
        Assert.Equal(5, PagesOf(order, 1).Count);
        Assert.Null(Assert.Single(PagesOf(order, 5)).NextCursor);
    }

    [Fact]
    public void ARowThatIsAddedOrRemoved_DoesNotMoveTheOthers()
    {
        PageOrder<Row> order = Orders["time and number, largest first"];
        List<Row> rows = [.. Rows];
        PagedResponse<Row> first = PageOf(order, rows, new PageRequest(2));
        Assert.Equal([5, 4], first.Items.Select(row => row.Id));

        // A new row comes before the first page, and the row of the cursor itself goes away.
        rows.Add(new Row(6, Noon.AddMicroseconds(3), "f.example"));
        rows.RemoveAll(row => row.Id == 4);

        Assert.Equal([3, 2], PageOf(order, rows, new PageRequest(2, first.NextCursor)).Items.Select(row => row.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("%")]
    [InlineData("W10")] // []
    [InlineData("bnVsbA")] // null
    [InlineData("e30")] // {}
    [InlineData("WyJyb3dzIg")] // ["rows"
    [InlineData("WyJyb3dzIiwiXHVkODAwIiwiMyJd")] // ["rows","\ud800","3"], which .NET cannot read as a text
    public void ATextThatIsNoCursor_IsRefused(string cursor) => AssertRefused("time and number, smallest first", cursor);

    [Theory]
    [InlineData("other", First, "3")]
    [InlineData("rows", First)]
    [InlineData("rows", First, "3", "4")]
    [InlineData("rows", "yesterday", "3")]
    [InlineData("rows", First, "three")]
    [InlineData("rows", null, "3")]
    [InlineData(null, First, "3")]
    [InlineData("rows", First, " 3")]
    [InlineData("rows", "2026-12-26T12:00:00Z", "3")]
    [InlineData("rows", "2026-12-26T13:00:00.0000000+01:00", "3")] // PostgreSQL takes only a time in UTC.
    public void ACursorThatIsNotOfThisList_IsRefused(params string?[] parts) =>
        AssertRefused("time and number, smallest first", CursorOf(parts));

    [Theory]
    [InlineData("a\0.example")]
    [InlineData("\0")]
    public void ATextWithTheCharacterU0000_IsRefused(string host) =>
        AssertRefused("text, smallest first", CursorOf("rows", host)); // PostgreSQL takes no such text.

    [Fact]
    public void ACursorOfTheListItself_IsAccepted()
    {
        Assert.True(Orders["time and number, smallest first"].Accepts(CursorOf("rows", First, "3")));
        Assert.True(Orders["text, smallest first"].Accepts(CursorOf("rows", "ä.example")));
    }

    [Fact]
    public void TheSql_StartsAtTheRow()
    {
        using KyberwareDbContext db = CreateContext();

        string sql = LinkRepository.Order
            .Select(db.Links.IgnoreQueryFilters(), new PageRequest(50, CursorOf("links", First, "130134219059236864")))
            .ToQueryString();

        // An index can start at "created_at <= x". With "created_at < x OR (created_at = x AND id < y)", the database reads
        // each row of the pages before.
        Assert.Contains("WHERE l.created_at <= @", sql, StringComparison.Ordinal);
        Assert.Contains(" AND (l.created_at < @", sql, StringComparison.Ordinal);
        Assert.Contains(" OR l.id < @", sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY l.created_at DESC, l.id DESC", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSqlOfATextKey_ComparesInTheDatabase()
    {
        using KyberwareDbContext db = CreateContext();

        string sql = DomainRepository.Order
            .Select(db.Domains.IgnoreQueryFilters(), new PageRequest(50, CursorOf("domains", "go.example")))
            .ToQueryString();

        Assert.Contains("WHERE d.host > @", sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY d.host", sql, StringComparison.Ordinal);
    }

    private static void AssertRefused(string name, string cursor)
    {
        Assert.False(Orders[name].Accepts(cursor));
        Assert.Throws<ArgumentException>(() => PageOf(Orders[name], Rows, new PageRequest(2, cursor)));
    }

    private static List<PagedResponse<Row>> PagesOf(PageOrder<Row> order, int limit)
    {
        List<PagedResponse<Row>> pages = [PageOf(order, Rows, new PageRequest(limit))];

        while (pages[^1].NextCursor is { } cursor)
        {
            Assert.True(order.Accepts(cursor));
            Assert.InRange(pages.Count, 1, Rows.Length);
            pages.Add(PageOf(order, Rows, new PageRequest(limit, cursor)));
        }

        return pages;
    }

    /// <summary>One page as <see cref="PageOrder.ToPageAsync"/> reads it, but from memory.</summary>
    private static PagedResponse<Row> PageOf(PageOrder<Row> order, IEnumerable<Row> rows, PageRequest page) =>
        order.Page([.. order.Select(rows.AsQueryable(), page)], page.Limit);

    private static string CursorOf(params string?[] parts) =>
        Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(parts));

    private static KyberwareDbContext CreateContext()
    {
        // Translation only: the connection string is parsed, never opened.
        DbContextOptions<KyberwareDbContext> options = new DbContextOptionsBuilder<KyberwareDbContext>()
            .UseNpgsql("Host=localhost;Database=kyberware_unit_tests")
            .Options;

        return new KyberwareDbContext(options, new AmbientTenantContext(), TimeProvider.System);
    }

    private sealed record Row(long Id, DateTimeOffset At, string Host);
}
