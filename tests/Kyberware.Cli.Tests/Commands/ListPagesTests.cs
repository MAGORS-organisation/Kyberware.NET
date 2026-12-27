using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Cli.Tests.Commands.Status;
using Kyberware.Cli.Tests.Commands.Webhooks;
using Kyberware.Cli.Tests.Commands.Workspaces;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// Every command that reads a list of the API, against a server that puts one item on a page. A new command that shows a list
/// belongs into <see cref="Lists"/>, and one that finds an object in a list into <see cref="Lookups"/>.
/// </summary>
public sealed class ListPagesTests
{
    private const string SecondTemplateId = "0193a7c2-0000-7000-8000-00000000c002";

    /// <summary>The commands that show a list.</summary>
    private static readonly Dictionary<string, ListCommand> Lists = new(StringComparer.Ordinal)
    {
        ["domains list"] = new(
            WorkspaceFixtures.DomainsPath,
            [WorkspaceFixtures.DomainObject(), WorkspaceFixtures.DomainObject("second.example.com", WorkspaceFixtures.OtherDomainId, isDefault: false)],
            "second.example.com"),
        ["domains history go.example.com"] = new(
            WorkspaceFixtures.VerificationsPath(),
            [
                WorkspaceFixtures.RecordObject("dns", "ok", "2026-11-30T09:00:00+00:00"),
                WorkspaceFixtures.RecordObject("dns", "ok", "2026-11-29T09:00:00+00:00"),
            ],
            "2026-11-29",
            cli => WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject())),
        ["apps list"] = new(
            WorkspaceFixtures.AppsPath,
            [WorkspaceFixtures.IosAppObject(), WorkspaceFixtures.AndroidAppObject("com.example.second")],
            "com.example.second",
            cli => WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject())),
        ["apps sdk-keys list com.example.shop"] = new(
            WorkspaceFixtures.SdkKeysPath(),
            [WorkspaceFixtures.SdkKeyObject(), WorkspaceFixtures.SdkKeyObject(WorkspaceFixtures.OtherSdkKeyId, WorkspaceFixtures.OtherSdkPrefix)],
            WorkspaceFixtures.OtherSdkPrefix,
            cli => WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject())),
        ["keys list"] = new(
            WorkspaceFixtures.ApiKeysPath,
            [WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.EditorKeyObject()],
            WorkspaceFixtures.EditorKeyName),
        ["links list --all"] = new(
            WorkspaceFixtures.LinksPath,
            [LinkFixtures.LinkObject(), LinkFixtures.LinkObject("second", LinkFixtures.OtherLinkId)],
            "go.example.com/second"),
        ["links versions autumn"] = new(
            LinkFixtures.LinkPath + "/versions",
            [Version(2, "The newest note"), Version(1, "The oldest note")],
            "The oldest note",
            cli => cli.Answer(WorkspaceFixtures.LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()))),
        ["links templates list"] = new(
            "/api/v1/links/templates",
            [LinkFixtures.TemplateObject(), LinkFixtures.TemplateObject("Second", SecondTemplateId)],
            "Second"),
        ["webhooks list"] = new(
            WebhookFixtures.WebhooksPath,
            [WebhookFixtures.WebhookObject(), WebhookFixtures.WebhookObject(WebhookFixtures.OtherId, "https://second.example.com/hook")],
            "second.example.com/hook"),
        ["webhooks deliveries list"] = new(
            WebhookFixtures.DeliveriesPath,
            [WebhookFixtures.Delivered(), WebhookFixtures.GivenUp()],
            WebhookFixtures.GivenUpShort,
            cli => WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject())),
        ["workspaces list"] = new(
            WorkspaceJson.TenantsPath,
            [WorkspaceJson.Default(), WorkspaceJson.Acme()],
            "acme",
            cli => WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default())),
        ["abuse reports"] = new(
            AbuseFixtures.ReportsPath,
            [AbuseFixtures.B(), AbuseFixtures.C()],
            AbuseFixtures.ShortC,
            cli =>
            {
                AbuseFixtures.AnswerLink(cli);
                AbuseFixtures.AnswerLink(cli, AbuseFixtures.OtherLinkId, "winter");
            }),
        ["abuse queue"] = new(AbuseFixtures.QueuePath, [AbuseFixtures.B(), AbuseFixtures.C()], AbuseFixtures.ShortC, AbuseFixtures.AnswerWorkspaces),
    };

    /// <summary>The commands that find an object in a list: here it is the second item of the list of another command.</summary>
    private static readonly Dictionary<string, Lookup> Lookups = new(StringComparer.Ordinal)
    {
        ["domains get second.example.com"] = new("domains list", null, WorkspaceFixtures.OtherDomainId, cli => WorkspaceFixtures.AnswerApps(cli)),
        ["apps get com.example.second"] = new("apps list", null, WorkspaceFixtures.AndroidAppId),
        ["apps sdk-keys revoke com.example.shop SdKy5678 --yes"] = new(
            "apps sdk-keys list com.example.shop",
            HttpMethod.Delete,
            WorkspaceFixtures.SdkKeyPath(keyId: WorkspaceFixtures.OtherSdkKeyId)),
        ["keys revoke ci-links --yes"] = new("keys list", HttpMethod.Delete, WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.EditorKeyId)),
        ["links get second"] = new(
            "links list --all",
            null,
            LinkFixtures.OtherLinkId,
            cli => WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject())),
        ["links templates get Second"] = new("links templates list", null, SecondTemplateId),
        ["webhooks remove 6f3b0c24 --yes"] = new("webhooks list", HttpMethod.Delete, WebhookFixtures.WebhookPath(WebhookFixtures.OtherId)),
        ["webhooks deliveries replay 9f3a4b06"] = new(
            "webhooks deliveries list",
            HttpMethod.Post,
            WebhookFixtures.ReplayPath(WebhookFixtures.GivenUpId)),
        ["workspaces delete acme --yes"] = new("workspaces list", HttpMethod.Delete, WorkspaceJson.TenantPath(WorkspaceJson.AcmeId)),
        ["abuse decide 5e0b9c21 --decision confirmed --note Checked"] = new(
            "abuse queue",
            HttpMethod.Post,
            AbuseFixtures.DecisionPath(AbuseFixtures.ReportC)),
    };

    /// <summary>Every command of <see cref="Lists"/>, as a table and as JSON.</summary>
    public static TheoryData<string, string> ListCommands
    {
        get
        {
            TheoryData<string, string> data = [];
            foreach (string command in Lists.Keys)
            {
                data.Add(command, "table");
                data.Add(command, "json");
            }

            return data;
        }
    }

    /// <summary>Every command of <see cref="Lookups"/>.</summary>
    public static TheoryData<string> LookupCommands => [.. Lookups.Keys];

    [Theory]
    [MemberData(nameof(ListCommands))]
    public async Task A_list_shows_the_items_of_every_page(string command, string format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ListCommand list = Lists[command];
        list.AnswerPages(cli);

        int exit = await RunAsync(cli, command, format);

        Assert.True(exit == ExitCodes.Success, cli.Stderr);
        Assert.Contains(list.Second, cli.Stdout, StringComparison.Ordinal);
        Assert.Contains(cli.RequestsTo(HttpMethod.Get, list.Path), request => request.Uri.Query.Contains("&cursor=", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ListCommands))]
    public async Task A_list_whose_cursor_comes_back_ends_with_an_error_and_shows_nothing(string command, string format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ListCommand list = Lists[command];
        list.Others?.Invoke(cli);
        cli.Answer(HttpMethod.Get, list.Path, HttpStatusCode.OK, "{\"items\":[" + list.Items[0].ToJsonString() + "],\"next_cursor\":\"again\"}");

        int exit = await RunAsync(cli, command, format);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Stdout);
        Assert.Contains(
            "✗ The Kyberware server at https://go.example.test answered GET " + list.Path + " with the cursor of an earlier page, so the list has no end.",
            cli.StderrLines);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, list.Path).Count);
    }

    [Theory]
    [MemberData(nameof(ListCommands))]
    public async Task Ctrl_c_before_the_last_page_shows_no_part_of_the_list(string command, string format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ListCommand list = Lists[command];
        list.AnswerPages(cli);
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        int pages = 0;
        cli.OnRequest(HttpMethod.Get, list.Path, () =>
        {
            if (++pages == 2)
            {
                interrupt.Cancel();
            }
        });

        int exit = await RunAsync(cli, command, format);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, list.Path).Count);
    }

    [Theory]
    [MemberData(nameof(ListCommands))]
    public async Task An_older_server_is_named_and_nothing_is_shown(string command, string format)
    {
        // It answers with a list, but it does not know the parameters of this client, so the list can be wrong.
        using CliHarness cli = new() { ServerNamesItsApi = false };
        await cli.SeedSignedInAsync();
        Lists[command].AnswerPages(cli);

        int exit = await RunAsync(cli, command, format);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal(
            [
                "✗ This server is too old for this CLI client.",
                "  The server must have version 1.0.0-b1 or later. Update it first, or install the CLI client of the server's release.",
            ],
            cli.StderrLines);
        Assert.Single(cli.Requests);
    }

    [Theory]
    [MemberData(nameof(LookupCommands))]
    public async Task An_object_is_found_on_every_page(string command)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Lookup lookup = Lookups[command];
        Lists[lookup.List].AnswerPages(cli);
        lookup.Others?.Invoke(cli);
        if (lookup.Method is { } write)
        {
            cli.AnswerWith(write, lookup.Target, _ => lookup.Target.EndsWith("/replay", StringComparison.Ordinal)
                ? WebhookFixtures.ReplayResponse(WebhookFixtures.GivenUpId)
                : new HttpResponseMessage(HttpStatusCode.NoContent));
        }

        int exit = await cli.RunAsync(command.Split(' '));

        Assert.True(exit == ExitCodes.Success, cli.Stderr);
        Assert.Contains(cli.RequestsTo(HttpMethod.Get, Lists[lookup.List].Path), request => request.Uri.Query.Contains("&cursor=", StringComparison.Ordinal));
        if (lookup.Method is { } method)
        {
            Assert.Single(cli.RequestsTo(method, lookup.Target));
        }
        else
        {
            Assert.Contains(lookup.Target, cli.Stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Whoami_finds_the_key_in_use_behind_other_keys()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        cli.AnswerPages(WorkspaceFixtures.ApiKeysPath, [WorkspaceFixtures.EditorKeyObject(), WorkspaceFixtures.InUseKeyObject()], pageSize: 1);

        int exit = await cli.RunAsync("whoami");

        Assert.True(exit == ExitCodes.Success, cli.Stderr);
        Assert.Contains(WorkspaceFixtures.InUseKeyName, cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("owner", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_checks_the_keys_of_every_page()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        cli.AnswerPages(WorkspaceFixtures.ApiKeysPath, [WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.BootstrapKeyObject()], pageSize: 1);

        _ = await cli.RunAsync("status");

        Assert.Contains("root-bootstrap", cli.Stdout, StringComparison.Ordinal);
    }

    private static Task<int> RunAsync(CliHarness cli, string command, string format) =>
        cli.RunAsync([.. command.Split(' '), "--output", format]);

    private static JsonObject Version(int number, string note) =>
        new()
        {
            ["version"] = number,
            ["changed_at"] = "2026-11-2" + (char)('0' + number) + "T09:30:00+00:00",
            ["change_note"] = note,
            ["snapshot"] = LinkFixtures.LinkObject(version: number),
        };

    /// <summary>A command that shows a list.</summary>
    /// <param name="Path">The path of the list.</param>
    /// <param name="Items">Its two items, in the order of the server.</param>
    /// <param name="Second">A text that only the second item has.</param>
    /// <param name="Others">Answers the other requests of the command.</param>
    private sealed record ListCommand(string Path, JsonObject[] Items, string Second, Action<CliHarness>? Others = null)
    {
        /// <summary>Answers the list with one item on a page. Of the lists by status, only the one of the new objects has items.</summary>
        public void AnswerPages(CliHarness cli)
        {
            Others?.Invoke(cli);
            cli.AnswerWith(HttpMethod.Get, Path, request =>
            {
                string query = request.RequestUri!.Query;
                bool other = query.Contains("status=", StringComparison.Ordinal) && !query.Contains("status=new", StringComparison.Ordinal);
                return CliHarness.PageResponse(request, other ? [] : Items, pageSize: 1);
            });
        }
    }

    /// <summary>A command that finds an object in a list.</summary>
    /// <param name="List">The command that shows the list.</param>
    /// <param name="Method">The method of the request about the object, or <see langword="null"/> when the command shows its id.</param>
    /// <param name="Target">The path of that request, or the id.</param>
    /// <param name="Others">Answers the other requests of the command.</param>
    private sealed record Lookup(string List, HttpMethod? Method, string Target, Action<CliHarness>? Others = null);
}
