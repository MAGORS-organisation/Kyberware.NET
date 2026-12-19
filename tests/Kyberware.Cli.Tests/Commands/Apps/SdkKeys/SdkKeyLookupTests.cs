using Kyberware.Cli.Commands.Apps.SdkKeys;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Apps.SdkKeys;

public sealed class SdkKeyLookupTests
{
    [Fact]
    public void A_whole_key_stands_for_its_prefix()
    {
        SdkKeyLookup lookup = SdkKeyLookup.Parse(" " + WorkspaceFixtures.SdkSecret + " ");

        Assert.True(lookup.IsWholeKey);
        Assert.False(lookup.IsPartialKey);
        Assert.Equal(WorkspaceFixtures.SdkPrefix, lookup.Text);
        Assert.Equal(
            "Name keys by their prefix (SdKy1234): a whole key on a command line can end up in the shell history.",
            lookup.WholeKeyWarning);
    }

    [Fact]
    public void Part_of_a_key_is_recognized()
    {
        SdkKeyLookup lookup = SdkKeyLookup.Parse("kybsdk_SdKy1234_sDkSeCrEt0123456789sDk");

        Assert.False(lookup.IsWholeKey);
        Assert.True(lookup.IsPartialKey);
    }

    [Theory]
    [InlineData("SdKy1234")]
    [InlineData(" " + WorkspaceFixtures.SdkKeyId + " ")]
    public void A_prefix_or_an_id_is_taken_as_it_is(string text)
    {
        SdkKeyLookup lookup = SdkKeyLookup.Parse(text);

        Assert.False(lookup.IsWholeKey);
        Assert.False(lookup.IsPartialKey);
        Assert.Equal(text.Trim(), lookup.Text);
    }

    [Fact]
    public void A_prefix_is_compared_exactly_and_an_active_key_wins()
    {
        SdkKeyResponse revoked = Key(WorkspaceFixtures.OtherSdkKeyId, "SdKy1234", active: false);
        SdkKeyResponse active = Key(WorkspaceFixtures.SdkKeyId, "SdKy1234", active: true);

        Assert.Same(active, SdkKeyLookup.Find([revoked, active], "SdKy1234"));
        Assert.Same(revoked, SdkKeyLookup.Find([revoked], "SdKy1234"));
        Assert.Null(SdkKeyLookup.Find([active], "sdky1234"));
    }

    [Fact]
    public void An_id_finds_its_key_and_nothing_else()
    {
        SdkKeyResponse key = Key(WorkspaceFixtures.SdkKeyId, "SdKy1234", active: true);

        Assert.Same(key, SdkKeyLookup.Find([key], WorkspaceFixtures.SdkKeyId));
        Assert.Null(SdkKeyLookup.Find([key], WorkspaceFixtures.OtherSdkKeyId));
    }

    private static SdkKeyResponse Key(string id, string prefix, bool active) =>
        new()
        {
            Id = Guid.Parse(id),
            AppId = Guid.Parse(WorkspaceFixtures.IosAppId),
            Prefix = prefix,
            IsActive = active,
            CreatedAt = new DateTimeOffset(2026, 11, 25, 10, 0, 0, TimeSpan.Zero),
        };
}
