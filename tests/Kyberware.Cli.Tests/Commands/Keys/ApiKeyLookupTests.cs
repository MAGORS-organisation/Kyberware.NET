using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Keys;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Keys;

public sealed class ApiKeyLookupTests
{
    [Fact]
    public void An_id_finds_its_key()
    {
        ApiKeyResponse key = ApiKeyLookup.Find(Keys(), WorkspaceFixtures.EditorKeyId.ToUpperInvariant());

        Assert.Equal(WorkspaceFixtures.EditorPrefix, key.Prefix);
    }

    [Fact]
    public void A_prefix_finds_its_key_with_its_case_only()
    {
        Assert.Equal("ci-links", ApiKeyLookup.Find(Keys(), WorkspaceFixtures.EditorPrefix).Name);

        CliException ex = Assert.Throws<CliException>(() => ApiKeyLookup.Find(Keys(), WorkspaceFixtures.EditorPrefix.ToLowerInvariant()));
        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
    }

    [Fact]
    public void A_prefix_wins_over_a_name()
    {
        List<ApiKeyResponse> keys =
        [
            .. Keys(),
            Read(WorkspaceFixtures.ApiKeyObject(WorkspaceFixtures.EditorPrefix, "NaMe0001", "viewer", WorkspaceFixtures.NumberedId(1))),
        ];

        Assert.Equal("ci-links", ApiKeyLookup.Find(keys, WorkspaceFixtures.EditorPrefix).Name);
    }

    [Fact]
    public void A_name_is_compared_trimmed_and_ignoring_case()
    {
        List<ApiKeyResponse> keys =
        [
            .. Keys(),
            Read(WorkspaceFixtures.ApiKeyObject(" Deploy ", "DePl0001", "editor", WorkspaceFixtures.NumberedId(1))),
        ];

        Assert.Equal("DePl0001", ApiKeyLookup.Find(keys, "deploy").Prefix);
        Assert.Equal(WorkspaceFixtures.BootstrapPrefix, ApiKeyLookup.Find(keys, "ROOT-BOOTSTRAP").Prefix);
    }

    [Fact]
    public void A_revoked_key_is_found_by_name_when_no_active_key_has_it()
    {
        Assert.Equal(WorkspaceFixtures.RevokedPrefix, ApiKeyLookup.Find(Keys(), "old-laptop").Prefix);
    }

    [Fact]
    public void An_unknown_text_is_not_found_and_a_key_in_it_is_redacted()
    {
        CliException ex = Assert.Throws<CliException>(() => ApiKeyLookup.Find(Keys(), "a " + CliHarness.ApiKey));

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("There is no API key with the name, prefix or id a [redacted].", ex.Message);
        Assert.Equal(ApiKeyLookup.ListHint, ex.Hint);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_argument_is_a_usage_error(string reference)
    {
        CliException ex = Assert.Throws<CliException>(() => ApiKeyLookup.Normalize(reference));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("Name the API key by its name, prefix or id.", ex.Message);
    }

    [Fact]
    public void A_whole_key_stands_for_its_prefix()
    {
        Assert.Equal(WorkspaceFixtures.EditorPrefix, ApiKeyLookup.Normalize(" " + KeyTestSupport.WholeEditorKey + " "));
        Assert.Equal(WorkspaceFixtures.EditorPrefix, ApiKeyLookup.WholeKeyPrefix(KeyTestSupport.WholeEditorKey));
        Assert.Null(ApiKeyLookup.WholeKeyPrefix(WorkspaceFixtures.EditorPrefix));
        Assert.Null(ApiKeyLookup.WholeKeyPrefix(KeyTestSupport.PartialEditorKey));
    }

    [Fact]
    public void Part_of_a_key_is_a_usage_error_that_does_not_repeat_it()
    {
        CliException ex = Assert.Throws<CliException>(() => ApiKeyLookup.Normalize(KeyTestSupport.PartialEditorKey));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.DoesNotContain(WorkspaceFixtures.EditorPrefix, ex.Message, StringComparison.Ordinal);
        Assert.Equal("Name the key by its prefix; `kyberware keys list` shows the prefixes.", ex.Hint);
    }

    [Fact]
    public void A_name_and_a_prefix_are_kept_as_typed_but_trimmed()
    {
        Assert.Equal("ci-links", ApiKeyLookup.Normalize("  ci-links "));
        Assert.Equal(WorkspaceFixtures.EditorPrefix, ApiKeyLookup.Normalize(WorkspaceFixtures.EditorPrefix));
    }

    /// <summary>The key in use, the bootstrap key, an editor key and a revoked key, as the client reads them.</summary>
    private static List<ApiKeyResponse> Keys() =>
    [
        Read(WorkspaceFixtures.InUseKeyObject()),
        Read(WorkspaceFixtures.BootstrapKeyObject()),
        Read(WorkspaceFixtures.EditorKeyObject()),
        Read(WorkspaceFixtures.RevokedKeyObject()),
    ];

    private static ApiKeyResponse Read(JsonObject key) => WorkspaceFixtures.Read<ApiKeyResponse>(key);
}
