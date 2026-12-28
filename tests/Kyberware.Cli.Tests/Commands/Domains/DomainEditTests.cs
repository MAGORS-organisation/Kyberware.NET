using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Domains.DomainTestSupport;

namespace Kyberware.Cli.Tests.Commands.Domains;

public sealed class DomainEditTests
{
    private const string SwitchOffQuestion = "Switch off go.example.com? Its links answer 404 until it is switched on again.";

    private const string SwitchedOffWarning =
        "! Links on go.example.com now answer 404. Switch the domain on again with `kyberware domains edit go.example.com --activate`.";

    private const string NotVerifiedHint =
        "  Publish the TXT record that `kyberware domains get go.example.com` shows, then run "
        + "`kyberware domains verify go.example.com`, which switches the domain on.";

    [Fact]
    public async Task Only_the_given_member_is_sent()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerPatch(cli, WorkspaceFixtures.DomainObject(consentMode: "full"));

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--consent-mode", "full");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest patch = Assert.Single(Writes(cli));
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal(WorkspaceFixtures.DomainPath(), patch.Uri.AbsolutePath);
        AssertBody("""{"consent_mode_override":"full"}""", patch);
        AssertKey(patch);
        Assert.Equal(["✓ Domain go.example.com updated.", "· Changed: consent mode."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        AssertNoKeyOnReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Theory]
    [InlineData("inherit")]
    [InlineData("INHERIT")]
    [InlineData("")]
    public async Task Inherit_or_an_empty_value_clears_the_consent_override(string value)
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject(consentMode: "aggregate_only"));
        AnswerPatch(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--consent-mode", value);

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody("""{"consent_mode_override":""}""", Assert.Single(Writes(cli)));
    }

    [Fact]
    public async Task An_open_graph_option_changes_only_its_own_value()
    {
        using CliHarness cli = await SignedInAsync(false, WithDefaultOg());
        AnswerPatch(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--og-title", "Shop", "--og-image", "", "--og-type", "website");

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody("""{"default_og":{"title":"Shop","description":"Shoes","type":"website"}}""", Assert.Single(Writes(cli)));
        Assert.Equal(["✓ Domain go.example.com updated.", "· Changed: Open Graph defaults."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData("--og-title", "Old shop")]
    [InlineData("--og-type", "")]
    public async Task An_open_graph_value_that_the_domain_already_has_is_not_sent(string option, string value)
    {
        using CliHarness cli = await SignedInAsync(false, WithDefaultOg());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", option, value);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(["· Domain go.example.com already has these values, so nothing was saved."], cli.StdoutLines);
    }

    [Fact]
    public async Task Clear_og_alone_sends_an_empty_object()
    {
        using CliHarness cli = await SignedInAsync(false, WithDefaultOg());
        AnswerPatch(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--clear-og");

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody("""{"default_og":{}}""", Assert.Single(Writes(cli)));
        Assert.Equal(["✓ Domain go.example.com updated.", "· Changed: Open Graph defaults."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Clear_og_with_og_options_sends_the_named_values_alone()
    {
        using CliHarness cli = await SignedInAsync(false, WithDefaultOg());
        AnswerPatch(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--clear-og", "--og-title", "Shop");

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody("""{"default_og":{"title":"Shop"}}""", Assert.Single(Writes(cli)));
        Assert.Equal(["✓ Domain go.example.com updated.", "· Changed: Open Graph defaults."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData("--consent-mode", "aggregate_only")]
    [InlineData("--activate", null)]
    [InlineData("--no-default", null)]
    [InlineData("--default", null)]
    public async Task Values_the_domain_already_has_save_nothing(string option, string? value)
    {
        JsonObject domain = option == "--no-default"
            ? WorkspaceFixtures.DomainObject(isDefault: false, consentMode: "aggregate_only")
            : WorkspaceFixtures.DomainObject(consentMode: "aggregate_only");
        using CliHarness cli = await SignedInAsync(false, domain);
        AnswerPatch(cli, domain);
        string[] args = value is null
            ? ["domains", "edit", "go.example.com", option]
            : ["domains", "edit", "go.example.com", option, value];

        int exit = await cli.RunAsync(args);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(["· Domain go.example.com already has these values, so nothing was saved."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Values_the_domain_already_has_still_print_the_domain_for_scripts()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--activate", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(WorkspaceFixtures.DomainId, JsonNode.Parse(cli.Stdout)!["id"]!.GetValue<string>());
        Assert.Equal(["· Domain go.example.com already has these values, so nothing was saved."], cli.StderrLines);
    }

    [Fact]
    public async Task Without_an_option_there_is_nothing_to_change()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("domains", "edit", "go.example.com");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Nothing to change. Name at least one option, for example --default."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("--default", "--no-default")]
    [InlineData("--activate", "--deactivate")]
    public async Task Exclusive_options_are_refused_before_any_request(string first, string second)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", first, second);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Use either " + first + " or " + second + ", not both."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_unknown_consent_mode_names_inherit()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--consent-mode", "all");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ --consent-mode must be off, aggregate_only, full or inherit."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Default_on_the_default_domain_only_clears_the_other_defaults()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: true));
        AnswerPatch(
            cli,
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false),
            WorkspaceFixtures.OtherDomainId);

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--default");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest clear = Assert.Single(Writes(cli));
        Assert.Equal(WorkspaceFixtures.DomainPath(WorkspaceFixtures.OtherDomainId), clear.Uri.AbsolutePath);
        AssertBody("""{"is_default":false}""", clear);
        AssertKey(clear);
        Assert.Equal(
            ["✓ Domain go.example.com is the default domain for new links.", "· links.example.org is no longer the default domain."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Default_on_another_domain_writes_the_new_default_first_then_clears_the_old_one()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        AnswerPatch(
            cli,
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: true),
            WorkspaceFixtures.OtherDomainId);
        AnswerPatch(cli, WorkspaceFixtures.DomainObject(isDefault: false));

        int exit = await cli.RunAsync("domains", "edit", "links.example.org", "--default");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> writes = Writes(cli);
        Assert.Equal(2, writes.Count);
        Assert.Equal(WorkspaceFixtures.DomainPath(WorkspaceFixtures.OtherDomainId), writes[0].Uri.AbsolutePath);
        AssertBody("""{"is_default":true}""", writes[0]);
        Assert.Equal(WorkspaceFixtures.DomainPath(), writes[1].Uri.AbsolutePath);
        AssertBody("""{"is_default":false}""", writes[1]);
        Assert.NotEqual(AssertKey(writes[0]), AssertKey(writes[1]));
        Assert.Equal(
            ["✓ Domain links.example.org updated.", "· Changed: default.", "· go.example.com is no longer the default domain."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Activate_on_a_domain_waiting_for_dns_exits_5_without_a_write()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--activate");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(
            ["✗ go.example.com cannot be switched on before its DNS ownership is verified.", NotVerifiedHint],
            cli.StderrLines);
    }

    [Fact]
    public async Task Activate_on_an_active_domain_with_ownership_pending_is_left_out()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject(isActive: true));
        AnswerPatch(cli, WorkspaceFixtures.PendingDomainObject(isActive: true));

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--activate", "--consent-mode", "off");

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody("""{"consent_mode_override":"off"}""", Assert.Single(Writes(cli)));
    }

    [Fact]
    public async Task A_refusal_to_switch_on_an_unverified_domain_names_this_host()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.SwitchedOffDomainObject());
        cli.AnswerWith(
            HttpMethod.Patch,
            WorkspaceFixtures.DomainPath(),
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.Conflict,
                "domain-not-verified",
                "Publish the TXT record, then call POST /api/v1/domains/{id}/verify-ownership."));

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--activate");

        Assert.Equal(ExitCodes.InvalidData, exit);
        AssertBody("""{"is_active":true}""", Assert.Single(Writes(cli)));
        Assert.Equal(
            ["✗ The domain cannot be activated until its DNS ownership is verified.", NotVerifiedHint],
            cli.StderrLines);
    }

    [Fact]
    public async Task Deactivate_asks_and_switches_the_domain_off()
    {
        using CliHarness cli = await SignedInAsync(true, WorkspaceFixtures.DomainObject());
        AnswerPatch(cli, WorkspaceFixtures.SwitchedOffDomainObject());
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--deactivate");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([SwitchOffQuestion], cli.Prompt.Questions);
        AssertBody("""{"is_active":false}""", Assert.Single(Writes(cli)));
        Assert.Equal(["✓ Domain go.example.com updated.", "· Changed: active."], cli.StdoutLines);
        Assert.Equal(
            [SwitchedOffWarning],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_declined_deactivation_changes_nothing()
    {
        using CliHarness cli = await SignedInAsync(true, WorkspaceFixtures.DomainObject());
        AnswerPatch(cli, WorkspaceFixtures.SwitchedOffDomainObject());
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--deactivate", "--consent-mode", "off");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(["· Domain go.example.com was not changed."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_declined_deactivation_prints_the_current_domain_for_scripts()
    {
        using CliHarness cli = await SignedInAsync(true, WorkspaceFixtures.DomainObject());
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--deactivate", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(Writes(cli));
        Assert.True(JsonNode.Parse(cli.Stdout)!["is_active"]!.GetValue<bool>());
        Assert.Equal(["· Domain go.example.com was not changed."], cli.StderrLines);
    }

    [Fact]
    public async Task Yes_deactivates_without_asking()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerPatch(cli, WorkspaceFixtures.SwitchedOffDomainObject());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--deactivate", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        AssertBody("""{"is_active":false}""", Assert.Single(Writes(cli)));
    }

    [Fact]
    public async Task Without_a_terminal_deactivate_needs_yes()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerPatch(cli, WorkspaceFixtures.SwitchedOffDomainObject());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--deactivate");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(
            [
                "✗ Switching off domain go.example.com needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to deactivate it without asking.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Deactivating_a_domain_with_ownership_pending_says_it_cannot_come_back_on()
    {
        using CliHarness cli = await SignedInAsync(true, WorkspaceFixtures.PendingDomainObject(isActive: true));
        AnswerPatch(cli, WorkspaceFixtures.PendingDomainObject());
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--deactivate");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "Switch off go.example.com? Its links answer 404, and it cannot be switched on again until its DNS TXT record is "
                    + "verified. Until then, another workspace can take the host with a DNS record of its own, or without one while the "
                    + "domain has no links and no apps, and no visitor used it.",
            ],
            cli.Prompt.Questions);
        Assert.Equal(
            ["! Links on go.example.com now answer 404 until `kyberware domains verify go.example.com` succeeds."],
            cli.StderrLines);
    }

    [Fact]
    public async Task The_changed_names_follow_the_member_order()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        AnswerPatch(cli, WorkspaceFixtures.SwitchedOffDomainObject(isDefault: false));

        int exit = await cli.RunAsync(
            "domains",
            "edit",
            "go.example.com",
            "--og-title",
            "Shop",
            "--consent-mode",
            "off",
            "--deactivate",
            "--no-default",
            "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody(
            """{"is_default":false,"is_active":false,"consent_mode_override":"off","default_og":{"title":"Shop"}}""",
            Assert.Single(Writes(cli)));
        Assert.Equal(
            ["✓ Domain go.example.com updated.", "· Changed: default, active, consent mode, Open Graph defaults."],
            cli.StdoutLines);
        Assert.Equal(
            [
                SwitchedOffWarning,
                "! No domain is the default now, so `kyberware links create` needs --domain.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task No_default_on_the_only_domain_does_not_warn()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerPatch(cli, WorkspaceFixtures.DomainObject(isDefault: false));

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--no-default");

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody("""{"is_default":false}""", Assert.Single(Writes(cli)));
        Assert.Equal(["✓ Domain go.example.com updated.", "· Changed: default."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Json_prints_the_answer_of_the_change()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerPatch(cli, WorkspaceFixtures.DomainObject(consentMode: "full"));

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--consent-mode", "full", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("full", JsonNode.Parse(cli.Stdout)!["consent_mode_override"]!.GetValue<string>());
        Assert.Equal(["✓ Domain go.example.com updated.", "· Changed: consent mode."], cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_change_domains_gets_the_change_domains_message()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        Forbid(cli, HttpMethod.Patch, WorkspaceFixtures.DomainPath());

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--consent-mode", "off", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(ChangeDomainsMessage, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(
            "  The server answered PATCH /api/v1/domains/" + WorkspaceFixtures.DomainId
                + " with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            cli.StderrLines);
        Assert.Contains(WhoamiHint, cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_list_domains_gets_the_change_domains_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("domains", "edit", "go.example.com", "--consent-mode", "off");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ChangeDomainsMessage, WhoamiHint], cli.StderrLines);
        Assert.Empty(Writes(cli));
    }

    /// <summary>Answers <c>PATCH /api/v1/domains/{id}</c> with the domain.</summary>
    private static void AnswerPatch(CliHarness cli, JsonObject domain, string id = WorkspaceFixtures.DomainId) =>
        cli.Answer(HttpMethod.Patch, WorkspaceFixtures.DomainPath(id), HttpStatusCode.OK, domain.ToJsonString());

    /// <summary>A domain with default Open Graph metadata.</summary>
    private static JsonObject WithDefaultOg()
    {
        JsonObject domain = WorkspaceFixtures.DomainObject();
        domain["default_og"] = new JsonObject
        {
            ["title"] = "Old shop",
            ["description"] = "Shoes",
            ["image_url"] = "https://example.com/card.png",
        };

        return domain;
    }
}
