using System.Net;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Commands.Keys;

/// <summary>
/// <c>kyberware keys revoke</c> in a token session (single sign-on): the last owner key that can manage API keys may
/// go after a typed confirmation in a terminal, which <c>--yes</c> does not answer (part 7 O decision 17).
/// </summary>
public sealed class KeyRevokeTokenSessionTests
{
    private const string LastKeyQuestion =
        "Type laptop to revoke API key \"laptop\" (" + CliHarness.KeyPrefix + ", owner), the last owner key that can manage API keys;"
        + " after that only owners who sign in with single sign-on can create or revoke API keys, and nothing restores key"
        + " management if single sign-on stops working (this cannot be undone):";

    private const string LastKeyWarning =
        "! \"laptop\" (" + CliHarness.KeyPrefix + ") was the last active owner key that can manage API keys. From now on only owners"
        + " who sign in with single sign-on can create or revoke API keys in this workspace; keep single sign-on working, because"
        + " nothing else restores key management.";

    private static readonly string LaptopPath = WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.InUseKeyId);

    [Fact]
    public async Task The_last_owner_key_is_revoked_after_its_name_is_typed_and_a_warning_follows()
    {
        using CliHarness cli = new() { Interactive = true };
        await SetUpLastOwnerKeyAsync(cli);
        cli.Prompt.Answers.Enqueue(" LAPTOP ");

        int exit = await cli.RunAsync("keys", "revoke", "laptop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([LastKeyQuestion], cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, LaptopPath));
        Assert.Equal(["✓ API key \"laptop\" (" + CliHarness.KeyPrefix + ") revoked."], cli.StdoutLines);
        Assert.Equal([LastKeyWarning], cli.StderrLines);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
    }

    [Fact]
    public async Task Another_answer_keeps_the_key()
    {
        using CliHarness cli = new() { Interactive = true };
        await SetUpLastOwnerKeyAsync(cli);
        cli.Prompt.Answers.Enqueue("desktop");

        int exit = await cli.RunAsync("keys", "revoke", "laptop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· API key \"laptop\" was kept."], cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, LaptopPath));
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task Yes_does_not_answer_the_question_in_a_terminal()
    {
        using CliHarness cli = new() { Interactive = true };
        await SetUpLastOwnerKeyAsync(cli);
        cli.Prompt.Answers.Enqueue("laptop");

        int exit = await cli.RunAsync("keys", "revoke", "laptop", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([LastKeyQuestion], cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, LaptopPath));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Without_a_terminal_the_last_owner_key_is_kept_with_or_without_yes(bool yes, bool inputOnlyRedirected)
    {
        using CliHarness cli = new() { Interactive = inputOnlyRedirected, InputRedirected = inputOnlyRedirected };
        await SetUpLastOwnerKeyAsync(cli);

        int exit = yes
            ? await cli.RunAsync("keys", "revoke", "laptop", "--yes")
            : await cli.RunAsync("keys", "revoke", "laptop");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Revoking the last owner key that can manage API keys needs a typed confirmation in a terminal.",
                "  Run `kyberware keys revoke " + CliHarness.KeyPrefix + "` in a terminal and type the answer there; --yes does not skip"
                    + " this question.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task With_another_owner_key_that_can_manage_keys_yes_answers_as_before()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.BootstrapKeyObject());
        cli.Answer(HttpMethod.Delete, LaptopPath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", "laptop", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, LaptopPath));
        Assert.DoesNotContain("last active owner key", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("signed in with this key", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_API_key_session_keeps_the_refusal()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerLastOwnerKey(cli);

        int exit = await cli.RunAsync("keys", "revoke", "laptop");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_over_a_sign_in_profile_keeps_the_refusal()
    {
        using CliHarness cli = new() { Interactive = true };
        await SetUpLastOwnerKeyAsync(cli);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;

        int exit = await cli.RunAsync("keys", "revoke", "laptop", "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains("is the last active owner key that can manage API keys", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Prompt.Questions);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
        Assert.Equal(0, cli.Tokens!.GetCalls);
    }

    [Fact]
    public async Task A_refused_revocation_names_the_role_a_sign_in_needs()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.EditorKeyObject());
        cli.AnswerStatus(WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.EditorKeyId), HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                "✗ This sign-in may not revoke API keys: that needs the owner role.",
                "  " + AccessDenied.TokenRoleHint,
            ],
            cli.StderrLines);
    }

    /// <summary>A token session whose workspace has one owner key that can manage keys: <c>laptop</c>.</summary>
    private static async Task SetUpLastOwnerKeyAsync(CliHarness cli)
    {
        await cli.SeedSignedInWithTokensAsync();
        AnswerLastOwnerKey(cli);
    }

    /// <summary>Answers a key list in which <c>laptop</c> is the last owner key that can manage keys, and its revocation.</summary>
    private static void AnswerLastOwnerKey(CliHarness cli)
    {
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.EditorKeyObject(),
            WorkspaceFixtures.ExpiredKeyObject(),
            WorkspaceFixtures.BootstrapKeyObject(revokedAt: "2026-11-30T10:00:00+00:00"));
        cli.Answer(HttpMethod.Delete, LaptopPath, HttpStatusCode.NoContent, string.Empty);
    }
}
