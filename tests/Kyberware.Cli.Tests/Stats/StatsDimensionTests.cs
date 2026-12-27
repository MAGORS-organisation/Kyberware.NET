using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsDimensionTests
{
    [Theory]
    [InlineData("country", "country")]
    [InlineData("region", "region")]
    [InlineData("platform", "platform")]
    [InlineData("os-family", "os_family")]
    [InlineData("os_family", "os_family")]
    [InlineData("device-class", "device_class")]
    [InlineData("device_class", "device_class")]
    [InlineData("channel", "channel")]
    [InlineData("language", "language")]
    [InlineData("referrer-host", "referrer_host")]
    [InlineData("referrer_host", "referrer_host")]
    [InlineData("decision", "decision")]
    [InlineData("link", "link")]
    [InlineData("template", "campaign")]
    [InlineData("campaign", "campaign")]
    [InlineData("ab-bucket", "ab_bucket")]
    [InlineData("ab_bucket", "ab_bucket")]
    [InlineData(" Channel ", "channel")]
    [InlineData("OS-FAMILY", "os_family")]
    public void Every_name_and_alias_reaches_the_api_name(string typed, string apiName) =>
        Assert.Equal(apiName, StatsDimension.Parse(typed).ApiName);

    [Fact]
    public void The_dimensions_are_listed_in_the_order_of_the_help()
    {
        Assert.Equal(
            ["country", "region", "platform", "os-family", "device-class", "channel", "language", "referrer-host", "decision", "link", "template", "ab-bucket"],
            StatsDimension.Names);
        Assert.Equal(
            ["country", "platform", "channel", "link", "template"],
            StatsDimension.All.Where(dimension => dimension.HasDailyTotals).Select(dimension => dimension.Name).ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_blank_dimension_is_refused(string? typed)
    {
        CliException error = Assert.Throws<CliException>(() => StatsDimension.Parse(typed));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Name the dimension, for example channel.", error.Message);
    }

    /// <summary>The keys were never the names of variants, so the old name of <c>ab-bucket</c> is an unknown one.</summary>
    [Theory]
    [InlineData("city")]
    [InlineData("ab-variant")]
    public void An_unknown_dimension_names_every_dimension(string typed)
    {
        CliException error = Assert.Throws<CliException>(() => StatsDimension.Parse(typed));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "\"" + typed + "\" is not a dimension. Use one of: country, region, platform, os-family, device-class, channel, language, referrer-host, decision, link, template, ab-bucket.",
            error.Message);
    }

    [Fact]
    public void A_key_typed_as_a_dimension_is_redacted()
    {
        CliException error = Assert.Throws<CliException>(() => StatsDimension.Parse(CliHarness.ApiKey));

        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
        Assert.StartsWith("\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Static_labels_name_channels_platforms_and_missing_values()
    {
        Assert.Equal("Instagram in-app", StatsDimension.Channel.StaticLabel("in_app_ig"));
        Assert.Equal("in_app_new", StatsDimension.Channel.StaticLabel("in_app_new"));
        Assert.Equal("iPhone/iOS", StatsDimension.Platform.StaticLabel("ios"));
        Assert.Equal("bot", StatsDimension.Platform.StaticLabel("bot"));
        Assert.Equal("no A/B test", StatsDimension.AbBucket.StaticLabel("unknown"));
        Assert.Equal("82", StatsDimension.AbBucket.StaticLabel("82"));
        Assert.Equal("no template", StatsDimension.Template.StaticLabel("unknown"));
        Assert.Equal("SK", StatsDimension.Parse("country").StaticLabel("SK"));
        Assert.Equal("unknown", StatsDimension.Parse("country").StaticLabel("unknown"));
    }

    [Fact]
    public void The_words_of_each_dimension_are_those_of_the_spec()
    {
        StatsDimension os = StatsDimension.Parse("os-family");
        StatsDimension bucket = StatsDimension.AbBucket;

        Assert.Equal(("OS family", "OS families", "OS family"), (os.Singular, os.Plural, os.Header));
        Assert.Equal(("A/B bucket", "A/B buckets", "A/B bucket"), (bucket.Singular, bucket.Plural, bucket.Header));
        Assert.Equal(("country", "countries", "Country"), (StatsDimension.Parse("country").Singular, StatsDimension.Parse("country").Plural, StatsDimension.Parse("country").Header));
        Assert.Equal(("template", "templates", "Template"), (StatsDimension.Template.Singular, StatsDimension.Template.Plural, StatsDimension.Template.Header));
    }
}
