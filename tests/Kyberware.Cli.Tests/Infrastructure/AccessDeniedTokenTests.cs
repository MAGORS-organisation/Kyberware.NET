using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>The real wording of refusals in token sessions; no test hook replaces it here.</summary>
public sealed class AccessDeniedTokenTests
{
    private const string RoleHint =
        "Your role comes from the identity provider; ask its administrator to change it. `kyberware whoami` shows the sign-in in use.";

    private const string WorkspaceHint =
        "Your workspace and role come from the identity provider; ask its administrator. `kyberware whoami` shows the sign-in in use.";

    public static TheoryData<string, string, string> RoleFactories => new()
    {
        { "change or check domains", nameof(AccessDenied.ChangeDomains), "the admin or owner role" },
        { "change apps or their SDK keys", nameof(AccessDenied.ChangeApps), "the admin or owner role" },
        { "list API keys", nameof(AccessDenied.ListKeys), "the admin or owner role" },
        { "create API keys", nameof(AccessDenied.CreateKeys), "the owner role" },
        { "revoke API keys", nameof(AccessDenied.RevokeKeys), "the owner role" },
        { "create links", nameof(AccessDenied.CreateLinks), "the editor, admin or owner role" },
        { "read webhooks or their deliveries", nameof(AccessDenied.ReadWebhooks), "the admin or owner role" },
        { "add, remove, test or replay webhooks", nameof(AccessDenied.ChangeWebhooks), "the owner role" },
        { "change the workspace", nameof(AccessDenied.ChangeWorkspace), "the owner role" },
        { "export the workspace", nameof(AccessDenied.ExportWorkspace), "the owner role" },
        { "erase install data", nameof(AccessDenied.EraseInstallData), "the owner role" },
    };

    public static TheoryData<string, string> ViewerFactories => new()
    {
        { "read domains", nameof(AccessDenied.ReadDomains) },
        { "read apps", nameof(AccessDenied.ReadApps) },
        { "read links", nameof(AccessDenied.ReadLinks) },
        { "read statistics", nameof(AccessDenied.ReadAnalytics) },
        { "read abuse reports", nameof(AccessDenied.ReadAbuseReports) },
        { "read the workspace", nameof(AccessDenied.ReadWorkspace) },
    };

    [Theory]
    [MemberData(nameof(RoleFactories))]
    public void A_refusal_names_the_role_it_needs(string action, string factory, string role)
    {
        CliException refusal = Refuse(factory);

        (string message, string hint) = AccessDenied.ForToken(refusal.Access!);

        Assert.Equal("This sign-in may not " + action + ": that needs " + role + ".", message);
        Assert.Equal(RoleHint, hint);
        Assert.DoesNotContain("scope", message, StringComparison.Ordinal);
        Assert.StartsWith("This API key may not " + action + ": that needs ", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(AccessDenied.Hint, refusal.Hint);
    }

    [Theory]
    [MemberData(nameof(ViewerFactories))]
    public void A_refusal_every_role_would_pass_means_no_workspace_or_role(string action, string factory)
    {
        (string message, string hint) = AccessDenied.ForToken(Refuse(factory).Access!);

        Assert.Equal("This sign-in may not " + action + ": the server found no active workspace or no role for it.", message);
        Assert.Equal(WorkspaceHint, hint);
    }

    [Fact]
    public void An_operator_refusal_names_the_operator_workspace_and_keeps_the_alternative_in_front()
    {
        CliException plain = AccessDenied.InstanceOperator("change workspaces", null);
        CliException withAlternative = AccessDenied.InstanceOperator(
            "list workspaces",
            null,
            "`kyberware workspace show` shows your own workspace.");

        (string message, string hint) = AccessDenied.ForToken(plain.Access!);
        (string listMessage, string listHint) = AccessDenied.ForToken(withAlternative.Access!);

        Assert.Equal(
            "This sign-in may not change workspaces: that needs the owner role in the workspace that operates this Kyberware server.",
            message);
        Assert.Equal(RoleHint, hint);
        Assert.Equal(
            "This sign-in may not list workspaces: that needs the owner role in the workspace that operates this Kyberware server.",
            listMessage);
        Assert.Equal("`kyberware workspace show` shows your own workspace. " + RoleHint, listHint);
        Assert.Equal(
            "This API key may not list workspaces: that needs an owner key with the tenants:write scope in the workspace that operates"
                + " this Kyberware server.",
            withAlternative.Message);
    }

    [Fact]
    public void A_requirement_with_an_unknown_role_keeps_the_API_key_texts()
    {
        AccessRequirement access = new("do something", "a key with the x:y scope", "superuser");

        (string message, string hint) = AccessDenied.ForToken(access);

        Assert.Equal("This API key may not do something: that needs a key with the x:y scope.", message);
        Assert.Equal(AccessDenied.Hint, hint);
    }

    [Theory]
    [InlineData("", "Sign in again with `kyberware login`.")]
    [InlineData(" --profile acme", "Sign in again with `kyberware login --profile acme`.")]
    public void A_401_asks_for_a_new_sign_in(string flag, string hint)
    {
        (string Message, string Hint)? wording = AccessDenied.ForTokenStatus(401, flag);

        Assert.Equal(("The server did not accept the single sign-on token.", hint), wording);
    }

    [Fact]
    public void A_403_names_the_role_and_the_workspace()
    {
        Assert.Equal(
            ("This sign-in may not do that: its role is too low, or the server found no active workspace for it.", WorkspaceHint),
            AccessDenied.ForTokenStatus(403, string.Empty));
    }

    /// <summary>Calls the factory of that name without a cause.</summary>
    private static CliException Refuse(string factory) =>
        Assert.IsType<CliException>(typeof(AccessDenied).GetMethod(factory)!.Invoke(null, [null]));

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(500)]
    public void Other_statuses_get_no_wording(int status)
    {
        Assert.Null(AccessDenied.ForTokenStatus(status, string.Empty));
    }
}
