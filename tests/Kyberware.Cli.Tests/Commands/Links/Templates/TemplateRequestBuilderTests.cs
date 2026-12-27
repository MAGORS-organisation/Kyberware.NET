using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Templates;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Commands.Links.Templates;

public sealed class TemplateRequestBuilderTests
{
    [Theory]
    [InlineData("Autumn", "Autumn")]
    [InlineData("  Autumn sale \t", "Autumn sale")]
    public void A_name_is_trimmed(string given, string expected) =>
        Assert.Equal(expected, TemplateRequestBuilder.ReadName(given));

    [Fact]
    public void A_name_may_have_200_characters_but_not_201()
    {
        Assert.Equal(200, TemplateRequestBuilder.ReadName(new string('a', 200)).Length);

        CliException error = Assert.Throws<CliException>(() => TemplateRequestBuilder.ReadName(new string('a', 201)));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(TemplateRequestBuilder.NameMessage, error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void A_missing_or_blank_name_is_refused(string? name)
    {
        CliException error = Assert.Throws<CliException>(() => TemplateRequestBuilder.ReadName(name));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The template name must be 1 to 200 characters.", error.Message);
    }

    [Fact]
    public void Without_options_there_are_no_changes()
    {
        Assert.False(new TemplateRequestBuilder().HasChanges);
        Assert.True(new TemplateRequestBuilder { ClearRules = true }.HasChanges);
        Assert.True(new TemplateRequestBuilder { Rules = [] }.HasChanges);
        Assert.True(new TemplateRequestBuilder { ReplaceTags = [] }.HasChanges);
        Assert.True(new TemplateRequestBuilder { TargetUrl = string.Empty }.HasChanges);
        Assert.True(new TemplateRequestBuilder { Og = new OgChanges(null, null, null, null, null, string.Empty) }.HasChanges);
    }

    [Fact]
    public void A_new_template_needs_a_name()
    {
        Assert.Throws<InvalidOperationException>(() => new TemplateRequestBuilder().BuildNew());
    }

    [Fact]
    public void A_new_template_normalizes_its_tags_and_leaves_out_blank_values()
    {
        TemplateRequestBuilder builder = new()
        {
            Name = "Autumn",
            TargetUrl = "  ",
            DeeplinkPath = " /campaign/autumn ",
            AddTags = ["Q4", " sale ", "q4"],
            Og = new OgChanges(string.Empty, null, null, null, " ", null),
        };

        CreateCampaignRequest request = builder.BuildNew();

        Assert.Equal("Autumn", request.Name);
        Assert.Null(request.TargetUrl);
        Assert.Equal("/campaign/autumn", request.DeeplinkPath);
        Assert.Equal(new[] { "q4", "sale" }, request.Tags);
        Assert.Null(request.Og);
        Assert.Empty(request.Utm);
        Assert.Empty(request.RoutingRules);
    }

    [Fact]
    public void A_change_names_only_the_members_whose_options_were_given()
    {
        CampaignResponse current = Current();

        Assert.Equal(new UpdateCampaignRequest(), new TemplateRequestBuilder().Apply(current));
        Assert.Equal(
            new UpdateCampaignRequest { Name = Change.To("Winter") },
            new TemplateRequestBuilder { Name = "Winter" }.Apply(current));
        Assert.Equal(
            new UpdateCampaignRequest { TargetUrl = Change.To<string?>(string.Empty), DeeplinkPath = Change.To<string?>("/winter") },
            new TemplateRequestBuilder { TargetUrl = " ", DeeplinkPath = " /winter " }.Apply(current));
        Assert.Equal(
            new UpdateCampaignRequest { Og = Change.To<OgMeta?>(null) },
            new TemplateRequestBuilder { ClearOg = true }.Apply(current));
    }

    [Fact]
    public void Clear_rules_wins_over_the_current_rules_and_a_rules_file_replaces_them()
    {
        CampaignResponse current = Current();
        RoutingRule[] replacement = [new() { Id = "default", Then = new RuleAction { Action = RoutingActionKind.Block } }];

        Assert.Empty(new TemplateRequestBuilder { ClearRules = true }.Apply(current).RoutingRules.Value!);
        Assert.Same(replacement, new TemplateRequestBuilder { Rules = replacement }.Apply(current).RoutingRules.Value);
    }

    [Fact]
    public void Utm_options_apply_clear_then_remove_then_set()
    {
        CampaignResponse current = Current();
        TemplateRequestBuilder builder = new()
        {
            ClearUtm = true,
            RemoveUtm = ["utm_source"],
            SetUtm = new Dictionary<string, string>(StringComparer.Ordinal) { [LinkOptionParsers.UtmSource] = "x" },
        };

        UpdateCampaignRequest request = builder.Apply(current);

        KeyValuePair<string, string> utm = Assert.Single(request.Utm.Value!);
        Assert.Equal("utm_source", utm.Key);
        Assert.Equal("x", utm.Value);
    }

    [Fact]
    public void Tag_options_skip_null_and_blank_tags_another_client_stored()
    {
        JsonObject stored = TemplateTestData.Full();
        stored["tags"] = new JsonArray("q4", null, " ", "sale");
        CampaignResponse current = JsonSerializer.Deserialize<CampaignResponse>(stored.ToJsonString(), KyberwareJson.Default)!;

        UpdateCampaignRequest added = new TemplateRequestBuilder { AddTags = ["promo"] }.Apply(current);
        UpdateCampaignRequest removed = new TemplateRequestBuilder { RemoveTags = ["sale"] }.Apply(current);

        Assert.Equal(["q4", "sale", "promo"], added.Tags.Value!);
        Assert.Equal(["q4"], removed.Tags.Value!);
    }

    private static CampaignResponse Current() =>
        JsonSerializer.Deserialize<CampaignResponse>(TemplateTestData.Full().ToJsonString(), KyberwareJson.Default)!;
}
