using System.Globalization;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class ShortIdTests
{
    private static readonly Guid InstallLike = new("3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13");

    [Fact]
    public void The_short_id_is_the_last_eight_hex_digits_in_lower_case()
    {
        Assert.Equal("2e4f8c13", ShortId.Of(InstallLike));
        Assert.Equal("2e4f8c13", ShortId.Of(new Guid("3F9C2A7E-51D0-4C8E-9A61-0B7D2E4F8C13")));
        Assert.Equal(ShortId.Length, ShortId.Of(Guid.Empty).Length);
    }

    [Theory]
    [InlineData("2e4f8c13", true)]
    [InlineData("2E4F8C13", true)]
    [InlineData(" 2e4f8c13 ", true)]
    [InlineData("0b7d2e4f8c13", true)]
    [InlineData("0b7d-2e4f8c13", true)]
    [InlineData("9a61-0b7d2e4f8c13", true)]
    [InlineData("2e4f8c1", false)]
    [InlineData("2e4f-8c1", false)]
    [InlineData("2e4f8c1g", false)]
    [InlineData("acme", false)]
    [InlineData("", false)]
    [InlineData("--------", false)]
    [InlineData("3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13", false)]
    [InlineData("3f9c2a7e51d04c8e9a610b7d2e4f8c13", false)]
    [InlineData("{3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13}", false)]
    public void A_short_form_is_hex_digits_and_hyphens_with_at_least_eight_digits_and_not_a_whole_id(string text, bool expected) =>
        Assert.Equal(expected, ShortId.IsShortForm(text));

    [Theory]
    [InlineData("2", true)]
    [InlineData("2e4f", true)]
    [InlineData(" 2e4f8c1 ", true)]
    [InlineData("2e-4f", true)]
    [InlineData("2e4f8c13", false)]
    [InlineData("", false)]
    [InlineData("-", false)]
    [InlineData("acme", false)]
    [InlineData("2e4g", false)]
    public void A_text_with_one_to_seven_hex_digits_is_too_short(string text, bool expected) =>
        Assert.Equal(expected, ShortId.IsTooShort(text));

    [Fact]
    public void Match_finds_the_ids_that_end_with_the_digits_ignoring_case_and_hyphens_in_list_order()
    {
        Guid first = new("0193a7c2-0000-7000-8000-00aa2e4f8c13");
        Guid other = new("0193a7c2-0000-7000-8000-000000000001");
        Guid second = new("0193a7c2-0000-7000-8000-00bb2e4f8c13");
        Guid[] ids = [first, other, second];

        Assert.Equal([first, second], ShortId.Match(ids, id => id, "2e4f8c13"));
        Assert.Equal([first, second], ShortId.Match(ids, id => id, "2E4F8C13"));
        Assert.Equal([second], ShortId.Match(ids, id => id, "bb2e-4f8c13"));
        Assert.Equal([second], ShortId.Match(ids, id => id, "8000-00bb2e4f8c13"));
        Assert.Empty(ShortId.Match(ids, id => id, "2e4f8c14"));
    }

    [Fact]
    public void Match_matches_at_the_end_only_never_at_the_start()
    {
        Guid id = new("0193a7c2-5b1e-7c3d-9f00-1234567890ab");

        Assert.Empty(ShortId.Match([id], value => value, "0193a7c2"));
        Assert.Single(ShortId.Match([id], value => value, "567890ab"));
    }

    [Fact]
    public void Match_reads_the_id_of_each_item()
    {
        (string Name, Guid Id)[] items = [("autumn", InstallLike), ("spring", Guid.Empty)];

        IReadOnlyList<(string Name, Guid Id)> matches = ShortId.Match(items, item => item.Id, "2e4f8c13");

        Assert.Equal("autumn", Assert.Single(matches).Name);
    }

    [Fact]
    public void A_text_without_hex_digits_matches_nothing()
    {
        Assert.Empty(ShortId.Match([InstallLike], id => id, "--"));
        Assert.Empty(ShortId.Match([InstallLike], id => id, string.Empty));
    }

    [Fact]
    public void Two_uuid_v7_ids_made_in_the_same_millisecond_have_different_short_ids()
    {
        DateTimeOffset now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        Guid first = Guid.CreateVersion7(now);
        Guid second = Guid.CreateVersion7(now);

        Assert.Equal(first.ToString("N", CultureInfo.InvariantCulture)[..8], second.ToString("N", CultureInfo.InvariantCulture)[..8]);
        Assert.NotEqual(ShortId.Of(first), ShortId.Of(second));
    }
}
