using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class AccessDeniedTests
{
    /// <summary>The alternative of <c>workspaces list</c> (index §1.7).</summary>
    private const string WorkspaceAlternative = "`kyberware workspace show` shows your own workspace.";

    /// <summary>The message of every operator-only refusal, after the action.</summary>
    private const string OperatorNeeds =
        ": that needs an owner key with the tenants:write scope in the workspace that operates this Kyberware server.";

    /// <summary>Every factory with the message the part 6 and part 7 specs give it (part 6 §1.1, part 7 §1.7).</summary>
    public static TheoryData<string, string> Factories => new()
    {
        { nameof(AccessDenied.ReadDomains), "This API key may not read domains: that needs a key with the domains:read scope." },
        {
            nameof(AccessDenied.ChangeDomains),
            "This API key may not change or check domains: that needs an admin or owner key with the domains:read and domains:write scopes."
        },
        { nameof(AccessDenied.ReadApps), "This API key may not read apps: that needs a key with the apps:read scope." },
        {
            nameof(AccessDenied.ChangeApps),
            "This API key may not change apps or their SDK keys: that needs an admin or owner key with the apps:read and apps:write scopes."
        },
        { nameof(AccessDenied.ListKeys), "This API key may not list API keys: that needs an admin or owner key with the keys:read scope." },
        { nameof(AccessDenied.CreateKeys), "This API key may not create API keys: that needs an owner key with the keys:write scope." },
        {
            nameof(AccessDenied.RevokeKeys),
            "This API key may not revoke API keys: that needs an owner key with the keys:read and keys:write scopes."
        },
        { nameof(AccessDenied.ReadLinks), "This API key may not read links: that needs a key with the links:read scope." },
        {
            nameof(AccessDenied.CreateLinks),
            "This API key may not create links: that needs an editor, admin or owner key with the links:write scope."
        },
        {
            nameof(AccessDenied.ReadWebhooks),
            "This API key may not read webhooks or their deliveries: that needs an admin or owner key with the keys:read scope."
        },
        {
            nameof(AccessDenied.ChangeWebhooks),
            "This API key may not add, remove, test or replay webhooks: that needs an owner key with the keys:read and keys:write scopes."
        },
        { nameof(AccessDenied.ReadAnalytics), "This API key may not read statistics: that needs a key with the analytics:read scope." },
        { nameof(AccessDenied.ReadAbuseReports), "This API key may not read abuse reports: that needs a key with the links:read scope." },
        { nameof(AccessDenied.ReadWorkspace), "This API key may not read the workspace: that needs a key with the tenants:read scope." },
        {
            nameof(AccessDenied.ChangeWorkspace),
            "This API key may not change the workspace: that needs an owner key with the tenants:read and tenants:write scopes."
        },
        {
            nameof(AccessDenied.ExportWorkspace),
            "This API key may not export the workspace: that needs an owner key with the keys:write scope."
        },
        {
            nameof(AccessDenied.EraseInstallData),
            "This API key may not erase install data: that needs an owner key with the keys:write scope."
        },
    };

    /// <summary>Every factory with the lowest role that may do what it refuses.</summary>
    public static TheoryData<string, string> MinimumRoles => new()
    {
        { nameof(AccessDenied.ReadDomains), AccessRequirement.Viewer },
        { nameof(AccessDenied.ChangeDomains), AccessRequirement.Admin },
        { nameof(AccessDenied.ReadApps), AccessRequirement.Viewer },
        { nameof(AccessDenied.ChangeApps), AccessRequirement.Admin },
        { nameof(AccessDenied.ListKeys), AccessRequirement.Admin },
        { nameof(AccessDenied.CreateKeys), AccessRequirement.Owner },
        { nameof(AccessDenied.RevokeKeys), AccessRequirement.Owner },
        { nameof(AccessDenied.ReadLinks), AccessRequirement.Viewer },
        { nameof(AccessDenied.CreateLinks), AccessRequirement.Editor },
        { nameof(AccessDenied.ReadWebhooks), AccessRequirement.Admin },
        { nameof(AccessDenied.ChangeWebhooks), AccessRequirement.Owner },
        { nameof(AccessDenied.ReadAnalytics), AccessRequirement.Viewer },
        { nameof(AccessDenied.ReadAbuseReports), AccessRequirement.Viewer },
        { nameof(AccessDenied.ReadWorkspace), AccessRequirement.Viewer },
        { nameof(AccessDenied.ChangeWorkspace), AccessRequirement.Owner },
        { nameof(AccessDenied.ExportWorkspace), AccessRequirement.Owner },
        { nameof(AccessDenied.EraseInstallData), AccessRequirement.Owner },
    };

    /// <summary>The fixed actions of the operator-only commands (index §1.7).</summary>
    public static TheoryData<string> OperatorActions =>
    [
        "list workspaces",
        "create workspaces",
        "change workspaces",
        "delete workspaces",
        "read the abuse queue of the server",
        "decide abuse reports",
        "quarantine links",
        "release links from quarantine",
    ];

    [Theory]
    [MemberData(nameof(Factories))]
    public void Each_refusal_names_what_the_key_may_not_do_and_what_that_needs(string factory, string message)
    {
        KyberwareApiException refusal = Forbidden();

        CliException ex = Create(factory)(refusal);

        Assert.Equal(message, ex.Message);
        Assert.Equal(ExitCodes.Unauthorized, ex.ExitCode);
        Assert.Equal("`kyberware whoami` shows the key in use.", ex.Hint);
        Assert.Equal(AccessDenied.Hint, ex.Hint);
        Assert.Same(refusal, ex.InnerException);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public void A_refusal_without_a_cause_has_no_inner_exception(string factory, string message)
    {
        CliException ex = Create(factory)(null);

        Assert.Equal(message, ex.Message);
        Assert.Null(ex.InnerException);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public void Each_refusal_carries_its_requirement_and_the_message_is_built_from_it(string factory, string message)
    {
        CliException ex = Create(factory)(Forbidden());

        AccessRequirement access = Assert.IsType<AccessRequirement>(ex.Access);
        Assert.Equal(message, "This API key may not " + access.Action + ": that needs " + access.KeyNeeds + ".");
        Assert.False(access.InstanceOperator);
        Assert.Null(access.Alternative);
    }

    [Theory]
    [MemberData(nameof(MinimumRoles))]
    public void Each_requirement_names_the_lowest_role_that_may(string factory, string role)
    {
        CliException ex = Create(factory)(null);

        Assert.Equal(role, ex.Access?.MinimumRole);
    }

    [Fact]
    public void For_builds_the_refusal_of_any_requirement()
    {
        AccessRequirement access = new("read domains", "a key with the domains:read scope", AccessRequirement.Viewer);
        KyberwareApiException refusal = Forbidden();

        CliException ex = AccessDenied.For(access, refusal);

        Assert.Equal("This API key may not read domains: that needs a key with the domains:read scope.", ex.Message);
        Assert.Equal(AccessDenied.Hint, ex.Hint);
        Assert.Equal(ExitCodes.Unauthorized, ex.ExitCode);
        Assert.Same(refusal, ex.InnerException);
        Assert.Same(access, ex.Access);
    }

    [Fact]
    public void Other_failures_carry_no_requirement()
    {
        Assert.Null(new CliException("The command failed.", ExitCodes.ServerError).Access);
    }

    [Theory]
    [MemberData(nameof(OperatorActions))]
    public void Only_the_instance_operator_may_and_without_an_alternative_the_hint_is_the_usual_one(string action)
    {
        KyberwareApiException refusal = Forbidden();

        CliException ex = AccessDenied.InstanceOperator(action, refusal);

        Assert.Equal("This API key may not " + action + OperatorNeeds, ex.Message);
        Assert.Equal(AccessDenied.Hint, ex.Hint);
        Assert.Equal(ExitCodes.Unauthorized, ex.ExitCode);
        Assert.Same(refusal, ex.InnerException);
        AccessRequirement access = Assert.IsType<AccessRequirement>(ex.Access);
        Assert.True(access.InstanceOperator);
        Assert.Equal(AccessRequirement.Owner, access.MinimumRole);
        Assert.Equal(action, access.Action);
        Assert.Null(access.Alternative);
    }

    [Fact]
    public void The_alternative_comes_before_the_hint()
    {
        CliException ex = AccessDenied.InstanceOperator("list workspaces", null, WorkspaceAlternative);

        Assert.Equal("This API key may not list workspaces" + OperatorNeeds, ex.Message);
        Assert.Equal("`kyberware workspace show` shows your own workspace. `kyberware whoami` shows the key in use.", ex.Hint);
        Assert.Equal(WorkspaceAlternative, ex.Access?.Alternative);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public void Without_token_wording_a_token_session_gets_the_api_key_texts()
    {
        AccessRequirement access = new("read domains", "a key with the domains:read scope", AccessRequirement.Viewer);
        using IDisposable wording = AccessDenied.ReplaceTokenWording(forToken: null, forTokenStatus: null);

        (string message, string hint) = AccessDenied.ForToken(access);

        Assert.Equal("This API key may not read domains: that needs a key with the domains:read scope.", message);
        Assert.Equal(AccessDenied.Hint, hint);
    }

    [Fact]
    public void Without_token_wording_the_alternative_still_comes_first()
    {
        CliException refusal = AccessDenied.InstanceOperator("list workspaces", null, WorkspaceAlternative);
        using IDisposable wording = AccessDenied.ReplaceTokenWording(forToken: null, forTokenStatus: null);

        (string message, string hint) = AccessDenied.ForToken(refusal.Access!);

        Assert.Equal(refusal.Message, message);
        Assert.Equal(refusal.Hint, hint);
    }

    [Fact]
    public void The_token_wording_replaces_message_and_hint_and_keeps_the_alternative_first()
    {
        AccessRequirement plain = new("read statistics", "a key with the analytics:read scope", AccessRequirement.Viewer);
        AccessRequirement withAlternative = AccessDenied.InstanceOperator("list workspaces", null, WorkspaceAlternative).Access!;
        List<AccessRequirement> asked = [];
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access =>
            {
                asked.Add(access);
                return ("This sign-in may not " + access.Action + ".", "Ask the administrator.");
            },
            forTokenStatus: null);

        Assert.Equal(("This sign-in may not read statistics.", "Ask the administrator."), AccessDenied.ForToken(plain));
        Assert.Equal(
            ("This sign-in may not list workspaces.", WorkspaceAlternative + " Ask the administrator."),
            AccessDenied.ForToken(withAlternative));
        Assert.Equal(new[] { plain, withAlternative }, asked);
    }

    [Fact]
    public void Without_token_wording_a_generic_refusal_keeps_its_texts()
    {
        using IDisposable wording = AccessDenied.ReplaceTokenWording(forToken: null, forTokenStatus: null);

        Assert.Null(AccessDenied.ForTokenStatus(401, string.Empty));
        Assert.Null(AccessDenied.ForTokenStatus(403, " --profile ci"));
    }

    [Fact]
    public void The_token_wording_of_a_generic_refusal_gets_the_status_and_the_profile_flag()
    {
        List<(int Status, string Flag)> asked = [];
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            forToken: null,
            (status, flag) =>
            {
                asked.Add((status, flag));
                return status == 401 ? ("The sign-in was refused.", "Sign in with `kyberware login" + flag + "`.") : null;
            });

        Assert.Equal(
            ("The sign-in was refused.", "Sign in with `kyberware login --profile ci`."),
            AccessDenied.ForTokenStatus(401, " --profile ci"));
        Assert.Null(AccessDenied.ForTokenStatus(403, string.Empty));
        Assert.Equal(new[] { (401, " --profile ci"), (403, string.Empty) }, asked);
    }

    [Fact]
    public void A_replaced_wording_ends_with_its_scope_and_restores_the_one_before()
    {
        AccessRequirement access = new("read links", "a key with the links:read scope", AccessRequirement.Viewer);
        using IDisposable outer = AccessDenied.ReplaceTokenWording(_ => ("outer", "outer hint"), forTokenStatus: null);

        using (AccessDenied.ReplaceTokenWording(_ => ("inner", "inner hint"), forTokenStatus: null))
        {
            Assert.Equal(("inner", "inner hint"), AccessDenied.ForToken(access));
        }

        Assert.Equal(("outer", "outer hint"), AccessDenied.ForToken(access));
    }

    [Fact]
    public async Task A_replaced_wording_stays_in_the_flow_that_replaced_it()
    {
        AccessRequirement access = new("read links", "a key with the links:read scope", AccessRequirement.Viewer);
        using IDisposable wording = AccessDenied.ReplaceTokenWording(forToken: null, forTokenStatus: null);
        using SemaphoreSlim replaced = new(0);
        using SemaphoreSlim seen = new(0);

        Task other = Task.Run(
            async () =>
            {
                using IDisposable mine = AccessDenied.ReplaceTokenWording(_ => ("other flow", "other hint"), forTokenStatus: null);
                replaced.Release();
                await seen.WaitAsync(TestContext.Current.CancellationToken);
            },
            TestContext.Current.CancellationToken);

        await replaced.WaitAsync(TestContext.Current.CancellationToken);
        (string message, _) = AccessDenied.ForToken(access);
        seen.Release();
        await other;

        Assert.Equal("This API key may not read links: that needs a key with the links:read scope.", message);
    }

    [Fact]
    public async Task Verbose_output_shows_the_refused_request_under_the_message()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext("--verbose");

        int exit = await CommandRunner.RunAsync(
            context,
            _ => Task.FromException<int>(AccessDenied.ReadDomains(Forbidden())),
            TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] expected =
        [
            "✗ This API key may not read domains: that needs a key with the domains:read scope.",
            "  The server answered GET /api/v1/domains with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110#section-15.5.4).",
            "  `kyberware whoami` shows the key in use.",
            "  Trace ID: 00-trace",
        ];
        Assert.Equal(expected, cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task Without_verbose_the_request_line_is_left_out()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();

        int exit = await CommandRunner.RunAsync(
            context,
            _ => Task.FromException<int>(AccessDenied.ChangeApps(Forbidden())),
            TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] expected =
        [
            "✗ This API key may not change apps or their SDK keys: that needs an admin or owner key with the apps:read and apps:write scopes.",
            "  `kyberware whoami` shows the key in use.",
        ];
        Assert.Equal(expected, cli.StderrLines);
    }

    [Fact]
    public void The_factories_fit_the_resolvers_forbidden_callback()
    {
        Func<Exception?, CliException>[] callbacks =
        [
            AccessDenied.ReadDomains,
            AccessDenied.ChangeDomains,
            AccessDenied.ReadApps,
            AccessDenied.ChangeApps,
            AccessDenied.ListKeys,
            AccessDenied.CreateKeys,
            AccessDenied.RevokeKeys,
            AccessDenied.ReadLinks,
            AccessDenied.CreateLinks,
            AccessDenied.ReadWebhooks,
            AccessDenied.ChangeWebhooks,
            AccessDenied.ReadAnalytics,
            AccessDenied.ReadAbuseReports,
            AccessDenied.ReadWorkspace,
            AccessDenied.ChangeWorkspace,
            AccessDenied.ExportWorkspace,
            AccessDenied.EraseInstallData,
        ];

        Assert.All(callbacks, callback => Assert.Equal(ExitCodes.Unauthorized, callback(null).ExitCode));
    }

    /// <summary>A 403 as the server's authentication pipeline answers it.</summary>
    private static KyberwareApiException Forbidden() =>
        new(
            "GET",
            "/api/v1/domains",
            403,
            new ApiProblem { Type = "https://tools.ietf.org/html/rfc9110#section-15.5.4", Title = "Forbidden", Status = 403, TraceId = "00-trace" },
            null);

    /// <summary>The factory with a name.</summary>
    private static Func<Exception?, CliException> Create(string factory) => factory switch
    {
        nameof(AccessDenied.ReadDomains) => AccessDenied.ReadDomains,
        nameof(AccessDenied.ChangeDomains) => AccessDenied.ChangeDomains,
        nameof(AccessDenied.ReadApps) => AccessDenied.ReadApps,
        nameof(AccessDenied.ChangeApps) => AccessDenied.ChangeApps,
        nameof(AccessDenied.ListKeys) => AccessDenied.ListKeys,
        nameof(AccessDenied.CreateKeys) => AccessDenied.CreateKeys,
        nameof(AccessDenied.RevokeKeys) => AccessDenied.RevokeKeys,
        nameof(AccessDenied.ReadLinks) => AccessDenied.ReadLinks,
        nameof(AccessDenied.CreateLinks) => AccessDenied.CreateLinks,
        nameof(AccessDenied.ReadWebhooks) => AccessDenied.ReadWebhooks,
        nameof(AccessDenied.ChangeWebhooks) => AccessDenied.ChangeWebhooks,
        nameof(AccessDenied.ReadAnalytics) => AccessDenied.ReadAnalytics,
        nameof(AccessDenied.ReadAbuseReports) => AccessDenied.ReadAbuseReports,
        nameof(AccessDenied.ReadWorkspace) => AccessDenied.ReadWorkspace,
        nameof(AccessDenied.ChangeWorkspace) => AccessDenied.ChangeWorkspace,
        nameof(AccessDenied.ExportWorkspace) => AccessDenied.ExportWorkspace,
        nameof(AccessDenied.EraseInstallData) => AccessDenied.EraseInstallData,
        _ => throw new ArgumentOutOfRangeException(nameof(factory), factory, "Unknown factory."),
    };
}
