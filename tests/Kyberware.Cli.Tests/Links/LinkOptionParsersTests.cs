using Kyberware.Cli.Links;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Tests.Links;

public sealed class LinkOptionParsersTests
{
    private static readonly OgChanges NoOg = new(null, null, null, null, null, null);

    [Fact]
    public void A_list_option_splits_commas_trims_and_drops_empty_entries()
    {
        Assert.Equal(
            new[] { "q4", "sale", "black friday", "x" },
            LinkOptionParsers.SplitList(["q4, sale", " black friday ,,", "", "x"]));
        Assert.Empty(LinkOptionParsers.SplitList(null));
    }

    [Fact]
    public void Utm_pairs_and_shortcuts_are_read_into_one_map()
    {
        Dictionary<string, string> utm = LinkOptionParsers.ParseUtm(
            ["utm_term=shoes", " utm_content = a=b,c "],
            "newsletter",
            "email",
            null,
            canRemove: false);

        Assert.Equal(4, utm.Count);
        Assert.Equal("shoes", utm["utm_term"]);
        Assert.Equal("a=b,c", utm["utm_content"]);
        Assert.Equal("newsletter", utm["utm_source"]);
        Assert.Equal("email", utm["utm_medium"]);
        Assert.Empty(LinkOptionParsers.ParseUtm(null, null, null, null, canRemove: false));
    }

    [Theory]
    [InlineData("utm_source")]
    [InlineData("=newsletter")]
    [InlineData("utm_source=")]
    [InlineData("")]
    public void A_malformed_pair_is_a_usage_error(string pair)
    {
        CliException error = Assert.Throws<CliException>(() => LinkOptionParsers.ParseUtm([pair], null, null, null, canRemove: false));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("--utm needs key=value, for example --utm utm_source=newsletter.", error.Message);
    }

    [Fact]
    public void A_key_set_by_utm_and_by_a_shortcut_is_a_usage_error()
    {
        CliException error = Assert.Throws<CliException>(
            () => LinkOptionParsers.ParseUtm(["utm_source=x"], "newsletter", null, null, canRemove: false));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("utm_source is set twice: by --utm and by --utm-source.", error.Message);
    }

    [Fact]
    public void A_key_set_twice_by_utm_is_a_usage_error()
    {
        CliException error = Assert.Throws<CliException>(
            () => LinkOptionParsers.ParseUtm(["utm_term=a", "utm_term=b"], null, null, null, canRemove: false));

        Assert.Equal("utm_term is set twice by --utm.", error.Message);
    }

    [Fact]
    public void An_empty_shortcut_on_an_edit_command_points_to_remove_utm()
    {
        CliException error = Assert.Throws<CliException>(() => LinkOptionParsers.ParseUtm(null, null, null, " ", canRemove: true));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("--utm-campaign needs a value. Remove a UTM parameter with --remove-utm utm_campaign.", error.Message);
    }

    [Fact]
    public void An_empty_shortcut_on_a_create_command_says_to_leave_the_option_out()
    {
        CliException error = Assert.Throws<CliException>(() => LinkOptionParsers.ParseUtm(null, "", null, null, canRemove: false));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("--utm-source needs a value. Leave the option out to set no utm_source.", error.Message);
        Assert.DoesNotContain("--remove-utm", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tags_are_replaced_then_removed_then_added_the_way_the_server_stores_them()
    {
        string[] current = ["q4", "sale"];

        Assert.Equal(new[] { "q4", "winter" }, LinkOptionParsers.ApplyTags(current, null, [" Winter "], ["SALE"]));
        Assert.Equal(new[] { "a", "b" }, LinkOptionParsers.ApplyTags(current, ["A", "b", "a"], [], []));
        Assert.Empty(LinkOptionParsers.ApplyTags(current, [], [], []));
        Assert.Equal(new[] { "q4", "sale" }, LinkOptionParsers.ApplyTags(current, null, ["Q4"], []));
        Assert.Equal(new[] { "q4", "sale" }, LinkOptionParsers.ApplyTags(current, null, ["sale"], ["sale"]));
    }

    [Fact]
    public void Utm_is_cleared_then_removed_then_set()
    {
        Dictionary<string, string> current = new(StringComparer.Ordinal)
        {
            ["utm_source"] = "old",
            ["utm_medium"] = "email",
        };

        IReadOnlyDictionary<string, string> cleared = LinkOptionParsers.ApplyUtm(
            current, new Dictionary<string, string> { ["utm_source"] = "x" }, [], clear: true);
        IReadOnlyDictionary<string, string> removedThenSet = LinkOptionParsers.ApplyUtm(
            current, new Dictionary<string, string> { ["utm_medium"] = "social" }, ["utm_medium", "utm_source"], clear: false);
        IReadOnlyDictionary<string, string> merged = LinkOptionParsers.ApplyUtm(
            current, new Dictionary<string, string> { ["utm_term"] = "shoes" }, [], clear: false);

        Assert.Equal(new Dictionary<string, string> { ["utm_source"] = "x" }, cleared);
        Assert.Equal(new Dictionary<string, string> { ["utm_medium"] = "social" }, removedThenSet);
        Assert.Equal(
            new Dictionary<string, string> { ["utm_source"] = "old", ["utm_medium"] = "email", ["utm_term"] = "shoes" },
            merged);
        Assert.Equal(2, current.Count);
    }

    [Fact]
    public void Open_graph_options_set_and_remove_fields_and_keep_the_rest()
    {
        OgMeta current = new() { Title = "Autumn", Description = "Sale", ImageUrl = "https://cdn.example.com/a.png" };

        OgMeta? changed = LinkOptionParsers.ApplyOg(current, NoOg with { Title = "Autumn sale", Description = "", SiteName = " Shop " }, clear: false);

        Assert.NotNull(changed);
        Assert.Equal("Autumn sale", changed.Title);
        Assert.Null(changed.Description);
        Assert.Equal("https://cdn.example.com/a.png", changed.ImageUrl);
        Assert.Equal("Shop", changed.SiteName);
        Assert.Null(changed.Type);
    }

    [Fact]
    public void Clearing_open_graph_comes_before_setting_fields()
    {
        OgMeta current = new() { Title = "Autumn", ImageUrl = "https://cdn.example.com/a.png", TwitterCard = "summary" };

        OgMeta? cleared = LinkOptionParsers.ApplyOg(current, NoOg, clear: true);
        OgMeta? clearedThenSet = LinkOptionParsers.ApplyOg(current, NoOg with { Type = "article" }, clear: true);

        Assert.Equal(new OgMeta(), cleared);
        Assert.Equal(new OgMeta { Type = "article" }, clearedThenSet);
    }

    [Fact]
    public void Without_open_graph_options_the_current_value_is_returned()
    {
        OgMeta current = new() { Title = "Autumn" };

        Assert.Same(current, LinkOptionParsers.ApplyOg(current, NoOg, clear: false));
        Assert.Null(LinkOptionParsers.ApplyOg(null, NoOg, clear: false));
        Assert.Equal(new OgMeta { Title = "New" }, LinkOptionParsers.ApplyOg(null, NoOg with { Title = "New" }, clear: false));
    }
}
