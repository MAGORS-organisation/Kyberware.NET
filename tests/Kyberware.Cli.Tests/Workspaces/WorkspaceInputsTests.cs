using Kyberware.Cli.Credentials;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Tests.Workspaces;

public sealed class WorkspaceInputsTests
{
    private const string SlugRule =
        "\" is not a workspace slug. Use 3 to 64 lower-case letters, digits, hyphens or underscores, for example acme.";

    [Theory]
    [InlineData("acme", "acme")]
    [InlineData("ACME", "acme")]
    [InlineData(" acme ", "acme")]
    [InlineData("ａｃｍｅ", "acme")]
    [InlineData("shop-eu_2", "shop-eu_2")]
    [InlineData("7e9f1a2b", "7e9f1a2b")]
    [InlineData("admin", "admin")]
    [InlineData("api", "api")]
    public void A_slug_is_folded_as_the_server_folds_it_and_link_slug_rules_do_not_apply(string typed, string slug)
    {
        Assert.Equal(slug, WorkspaceInputs.ParseSlug(typed));
        Assert.True(SlugPolicy.TryNormalize(typed, out string server));
        Assert.Equal(server, WorkspaceInputs.ParseSlug(typed));
    }

    [Fact]
    public void The_longest_slug_has_64_characters()
    {
        string slug = new('a', 64);

        Assert.Equal(slug, WorkspaceInputs.ParseSlug(slug));
    }

    [Theory]
    [InlineData("ac", "ac")]
    [InlineData("acme!", "acme!")]
    [InlineData("аcme", "аcme")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(" a b ", "a b")]
    public void A_text_that_is_not_a_workspace_slug_is_a_usage_error(string typed, string shown)
    {
        CliException error = Assert.Throws<CliException>(() => WorkspaceInputs.ParseSlug(typed));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("\"" + shown + SlugRule, error.Message);
        Assert.Null(error.Hint);
    }

    [Fact]
    public void A_slug_of_65_characters_is_too_long()
    {
        string typed = new('a', 65);

        CliException error = Assert.Throws<CliException>(() => WorkspaceInputs.ParseSlug(typed));

        Assert.Equal("\"" + typed + SlugRule, error.Message);
    }

    [Fact]
    public void A_key_pasted_as_a_slug_is_never_repeated()
    {
        CliException error = Assert.Throws<CliException>(() => WorkspaceInputs.ParseSlug(CliHarness.ApiKey + "!"));

        Assert.Equal("\"" + ApiKeyShape.Redacted + "!" + SlugRule, error.Message);
        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_invisible_character_in_a_refused_slug_is_shown_marked()
    {
        CliException error = Assert.Throws<CliException>(() => WorkspaceInputs.ParseSlug("ac‮me"));

        Assert.Equal("\"ac�me" + SlugRule, error.Message);
    }

    [Theory]
    [InlineData("acme", "acme")]
    [InlineData(" ACME ", "acme")]
    [InlineData("ＡＣＭＥ", "acme")]
    [InlineData("7E9F1A2B", "7e9f1a2b")]
    [InlineData(" Acme Corp! ", "acme corp!")]
    [InlineData("аcme", "аcme")]
    public void A_reference_is_folded_like_a_slug_and_anything_else_trimmed_in_lower_case(string typed, string folded)
    {
        Assert.Equal(folded, WorkspaceInputs.FoldSlug(typed));
        string expected = SlugPolicy.TryNormalize(typed, out string slug) ? slug : typed.Trim().ToLowerInvariant();
        Assert.Equal(expected, WorkspaceInputs.FoldSlug(typed));
    }

    [Theory]
    [InlineData(" acme ", "acme")]
    [InlineData("0193b114-8e2f-7a10-b3c4-4e7f0a31c9d2", "0193b114-8e2f-7a10-b3c4-4e7f0a31c9d2")]
    public void A_reference_is_trimmed(string typed, string reference)
    {
        Assert.Equal(reference, WorkspaceInputs.ParseReference(typed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_reference_asks_for_a_slug_or_id(string typed)
    {
        CliException error = Assert.Throws<CliException>(() => WorkspaceInputs.ParseReference(typed));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Name the workspace by its slug or id, for example acme.", error.Message);
    }

    [Theory]
    [InlineData("Acme Corp", "Acme Corp")]
    [InlineData("  Acme Corp ", "Acme Corp")]
    [InlineData("a", "a")]
    public void A_name_is_trimmed(string typed, string name)
    {
        Assert.Equal(name, WorkspaceInputs.ParseName(typed));
    }

    [Fact]
    public void A_name_of_200_characters_is_accepted()
    {
        string name = new('n', 200);

        Assert.Equal(name, WorkspaceInputs.ParseName(" " + name + " "));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void An_empty_or_too_long_name_is_a_usage_error(string? typed)
    {
        CliException error = Assert.Throws<CliException>(() => WorkspaceInputs.ParseName(typed ?? new string('n', 201)));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The workspace name must be 1 to 200 characters.", error.Message);
    }

    [Theory]
    [InlineData("off", "off")]
    [InlineData(" FULL ", "full")]
    [InlineData("Aggregate_Only", "aggregate_only")]
    public void A_consent_mode_is_read_in_either_case(string typed, string mode)
    {
        Assert.Equal(mode, WorkspaceInputs.ParseConsentMode(typed));
    }

    [Theory]
    [InlineData("aggregate-only")]
    [InlineData("inherit")]
    [InlineData("")]
    public void An_unknown_consent_mode_is_a_usage_error(string typed)
    {
        CliException error = Assert.Throws<CliException>(() => WorkspaceInputs.ParseConsentMode(typed));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("--consent-mode must be off, aggregate_only or full.", error.Message);
    }
}
