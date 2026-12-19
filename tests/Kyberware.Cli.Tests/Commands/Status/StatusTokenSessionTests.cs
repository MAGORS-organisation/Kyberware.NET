using System.Net;
using System.Text.Json;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Overview;

namespace Kyberware.Cli.Tests.Commands.Status;

/// <summary><c>kyberware status</c> in a token session (single sign-on): items worded for a role and a sign-in.</summary>
public sealed class StatusTokenSessionTests
{
    private const string NoWorkspaceInfo =
        "· The server found no active workspace or no role for this sign-in. Your workspace and role come from the identity provider;"
        + " ask its administrator.";

    [Fact]
    public async Task Readouts_the_sign_in_may_not_see_name_the_role_and_the_sign_in_instead_of_a_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.ApiKeysPath, HttpStatusCode.Forbidden);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.WebhooksPath, HttpStatusCode.Forbidden);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.AbuseReportsPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "Health",
                "  ✓ Domains      1 domain passed its last check",
                "  · API keys     your role may not see them (needs the admin or owner role)",
                "  · Webhooks     your role may not see them (needs the admin or owner role)",
                "  · Abuse        not visible to this sign-in",
            ],
            cli.StdoutLines[^5..]);
        Assert.DoesNotContain("this key", cli.Stdout, StringComparison.Ordinal);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
    }

    [Fact]
    public async Task A_setup_step_the_sign_in_may_not_see_says_so_also_when_it_is_optional()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.DomainsPath, HttpStatusCode.Forbidden);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.SdkKeysPath(), HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("status", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        string[] summaries = [.. document.RootElement.GetProperty("setup").GetProperty("steps").EnumerateArray()
            .Select(step => step.GetProperty("summary").GetString()!)];
        Assert.Contains(StatusItemWording.NotVisibleToSignIn, summaries);
        Assert.Contains(StatusItem.OptionalPrefix + StatusItemWording.NotVisibleToSignIn, summaries);
        Assert.DoesNotContain(summaries, summary => summary.Contains(AuthCommands.NotVisible, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Owner_keys_that_all_expire_soon_need_attention_because_single_sign_on_owners_still_manage_keys()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(expiresAt: "2026-12-10T12:00:00+00:00"));

        int table = await cli.RunAsync("status");
        string[] lines = cli.StdoutLines;
        cli.ClearOutput();
        int json = await cli.RunAsync("status", "--json");

        Assert.Equal(ExitCodes.Success, table);
        Assert.Contains(
            "  ! API keys     every owner key that can manage API keys expires by 2026-12-10 12:00; after that only owners who sign in"
                + " with single sign-on can create or revoke API keys",
            lines);
        Assert.Contains(lines, line => line.EndsWith("kyberware keys create --name <name> --role owner --expires-in 90d", StringComparison.Ordinal));
        Assert.Equal(ExitCodes.Success, json);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement keys = ApiKeysItem(document);
        Assert.Equal("attention", keys.GetProperty("state").GetString());
        Assert.Equal(HealthChecks.OwnerKeyCommand, keys.GetProperty("next").GetString());
        Assert.True(document.RootElement.GetProperty("needs_attention").GetBoolean());
        Assert.Equal("oidc", document.RootElement.GetProperty("sign_in").GetString());
    }

    [Fact]
    public async Task The_bootstrap_key_only_needs_revoking()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.BootstrapKeyObject());

        int exit = await cli.RunAsync("status", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement keys = ApiKeysItem(document);
        Assert.Equal("root-bootstrap is an Owner key without expiry", keys.GetProperty("summary").GetString());
        Assert.Equal("kyberware keys revoke root-bootstrap", keys.GetProperty("next").GetString());
        Assert.False(keys.TryGetProperty("then", out _));
        Assert.True(document.RootElement.GetProperty("needs_attention").GetBoolean());
    }

    [Fact]
    public async Task A_refused_workspace_is_named_in_the_heading_and_explained_after_the_health_checks()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.TenantPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(
            "Kyberware CLI " + CliApplication.ProductVersion + "  · go.example.test · workspace not visible to this sign-in",
            lines[0]);
        int abuse = Array.FindIndex(lines, line => line.StartsWith("  ✓ Abuse", StringComparison.Ordinal));
        int info = Array.IndexOf(lines, NoWorkspaceInfo);
        Assert.True(abuse >= 0 && info > abuse, "The information does not follow the health checks.");
    }

    [Fact]
    public async Task An_API_key_report_is_unchanged_but_for_its_sign_in()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.BootstrapKeyObject());
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.TenantPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("status", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.Equal("api_key", document.RootElement.GetProperty("sign_in").GetString());
        JsonElement keys = ApiKeysItem(document);
        Assert.Equal(HealthChecks.OwnerKeyCommand, keys.GetProperty("next").GetString());
        Assert.Equal(2, keys.GetProperty("then").GetArrayLength());
        Assert.DoesNotContain(NoWorkspaceInfo, cli.Stdout + cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void The_adaptation_leaves_other_items_and_API_key_sessions_alone()
    {
        StatusItem failed = new()
        {
            Id = HealthChecks.ApiKeysId,
            State = StatusState.Failed,
            Summary = "every owner key that can manage API keys expires by x" + StatusReport.NobodyManagesKeys,
            Next = HealthChecks.OwnerKeyCommand,
        };
        StatusItem other = failed with { Id = HealthChecks.WebhooksId };

        Assert.Same(failed, StatusReport.ForCredential(failed, CredentialKind.ApiKey));
        Assert.Same(other, StatusReport.ForCredential(other, CredentialKind.Token));
        StatusItem adapted = StatusReport.ForCredential(failed, CredentialKind.Token);
        Assert.Equal(StatusState.Attention, adapted.State);
        Assert.EndsWith(StatusReport.OnlySingleSignOnManagesKeys, adapted.Summary, StringComparison.Ordinal);
        Assert.Equal(HealthChecks.OwnerKeyCommand, adapted.Next);
    }

    private static JsonElement ApiKeysItem(JsonDocument document) =>
        document.RootElement.GetProperty("health").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == HealthChecks.ApiKeysId);
}
