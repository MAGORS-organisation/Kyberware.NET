using System.Text.Json.Nodes;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

using static Kyberware.Cli.Tests.Overview.OverviewTestData;

namespace Kyberware.Cli.Tests.Overview;

public sealed class SetupChecklistTests
{
    private const string OtherHost = WorkspaceFixtures.OtherHost;

    private const string ThirdHost = "aaa.example.net";

    private const string ThirdDomainId = "0193a7c2-0000-7000-8000-00000000d003";

    // ---------------------------------------------------------------------------------------------
    // The whole checklist
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void An_all_green_workspace_has_every_step_done()
    {
        IReadOnlyList<StatusItem> steps = SetupChecklist.Build(Snapshot(), TimeZoneInfo.Utc);

        Assert.Equal(["domain", "dns_check", "app", "first_link", "sdk_key"], steps.Select(step => step.Id));
        Assert.Equal(["Domain", "DNS check", "App", "First link", "SDK key"], steps.Select(step => step.Label));
        Assert.All(steps, step => Assert.Equal(StatusState.Ok, step.State));
        Assert.Equal(
            [
                "go.example.com, default",
                "https://go.example.com answers · checked 2026-11-30 09:00",
                "iOS · com.example.shop",
                "go.example.com/autumn",
                "SdKy1234 for iOS · com.example.shop",
            ],
            steps.Select(step => step.Summary));
        Assert.Equal([false, false, false, false, true], steps.Select(step => step.Optional));
        Assert.Equal(5, SetupChecklist.CountDone(steps));
        Assert.Equal("5 of 5 done", SetupChecklist.Progress(steps));
        Assert.False(SetupChecklist.HasOpenSteps(steps));
    }

    [Fact]
    public void An_empty_workspace_has_every_step_open_in_order()
    {
        WorkspaceSnapshot snapshot = Snapshot(domains: DomainList(), apps: AppList(), links: LinkList(), sdkKey: NoKey());

        IReadOnlyList<StatusItem> steps = SetupChecklist.Build(snapshot, TimeZoneInfo.Utc);

        Assert.Equal(
            [
                "none yet",
                "after the domain",
                "none yet · needed to open links in your app",
                "after the domain",
                "optional · after the app",
            ],
            steps.Select(step => step.Summary));
        Assert.All(steps, step => Assert.Equal(StatusState.Todo, step.State));
        Assert.Equal("kyberware domains add <host>", steps[0].Next);
        Assert.Null(steps[1].Next);
        Assert.Equal("kyberware apps add ios <bundle-id> --team-id <team-id>", steps[2].Next);
        Assert.Equal("kyberware apps add android <package-name> --fingerprint <sha256>", steps[2].Or);
        Assert.Null(steps[3].Next);
        Assert.Null(steps[4].Next);
        Assert.Equal("0 of 5 done", SetupChecklist.Progress(steps));
        Assert.True(SetupChecklist.HasOpenSteps(steps));
    }

    [Fact]
    public void Only_an_open_optional_step_does_not_count_as_open()
    {
        IReadOnlyList<StatusItem> steps = SetupChecklist.Build(Snapshot(sdkKey: NoKey()), TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Todo, steps[4].State);
        Assert.False(SetupChecklist.HasOpenSteps(steps));
        Assert.Equal("4 of 5 done", SetupChecklist.Progress(steps));
    }

    // ---------------------------------------------------------------------------------------------
    // Setup domain
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_setup_domain_is_the_default_one_else_the_only_one_else_the_first_by_host()
    {
        DomainResponse first = WorkspaceFixtures.Read<DomainResponse>(WorkspaceFixtures.DomainObject(isDefault: false));
        DomainResponse second = WorkspaceFixtures.Read<DomainResponse>(
            WorkspaceFixtures.DomainObject(OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: true));
        DomainResponse third = WorkspaceFixtures.Read<DomainResponse>(WorkspaceFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: false));

        Assert.Same(second, SetupChecklist.SetupDomain([first, second, third]));
        Assert.Same(first, SetupChecklist.SetupDomain([first]));
        Assert.Same(third, SetupChecklist.SetupDomain([first, third]));
        Assert.Null(SetupChecklist.SetupDomain([]));
    }

    // ---------------------------------------------------------------------------------------------
    // Domain
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Domain_not_visible_unknown_and_not_reported()
    {
        StatusItem forbidden = SetupChecklist.DomainItem(Snapshot(domains: Forbidden<IReadOnlyList<DomainResponse>>()));
        StatusItem notReported = SetupChecklist.DomainItem(Snapshot(domains: NotReported<IReadOnlyList<DomainResponse>>()));
        StatusItem failed = SetupChecklist.DomainItem(Snapshot(domains: Failed<IReadOnlyList<DomainResponse>>()));

        Assert.Equal((StatusState.NotVisible, "not visible to this key"), (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.NotVisible, "this server does not report them"), (notReported.State, notReported.Summary));
        Assert.Equal((StatusState.Unknown, "could not be read: The Kyberware server failed while handling the request."), (failed.State, failed.Summary));
        Assert.Null(failed.Next);
    }

    [Fact]
    public void Several_domains_and_none_default_need_a_default()
    {
        WorkspaceSnapshot snapshot = Snapshot(domains: DomainList(
            WorkspaceFixtures.DomainObject(isDefault: false),
            WorkspaceFixtures.DomainObject(OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false)));

        StatusItem item = SetupChecklist.DomainItem(snapshot);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("2 domains, none is the default", item.Summary);
        Assert.Equal("kyberware domains edit go.example.com --default", item.Next);
    }

    [Fact]
    public void A_switched_off_setup_domain_needs_switching_on()
    {
        StatusItem item = SetupChecklist.DomainItem(Snapshot(domains: DomainList(WorkspaceFixtures.SwitchedOffDomainObject())));

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("go.example.com is switched off", item.Summary);
        Assert.Equal("kyberware domains edit go.example.com --activate", item.Next);
    }

    [Fact]
    public void A_domain_waiting_for_its_record_is_done_as_a_domain()
    {
        StatusItem item = SetupChecklist.DomainItem(Snapshot(domains: DomainList(WorkspaceFixtures.PendingDomainObject())));

        Assert.Equal(StatusState.Ok, item.State);
        Assert.Equal("go.example.com, default", item.Summary);
    }

    [Fact]
    public void The_domain_text_names_the_default_and_counts_the_others()
    {
        StatusItem three = SetupChecklist.DomainItem(Snapshot(domains: DomainList(
            WorkspaceFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: false),
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false))));
        StatusItem only = SetupChecklist.DomainItem(Snapshot(domains: DomainList(WorkspaceFixtures.DomainObject(isDefault: false))));

        Assert.Equal("go.example.com, default, and 2 more", three.Summary);
        Assert.Equal("go.example.com", only.Summary);
        Assert.Equal(StatusState.Ok, only.State);
    }

    // ---------------------------------------------------------------------------------------------
    // DNS check
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Dns_check_not_visible_and_unknown_follow_the_domain_list()
    {
        StatusItem forbidden = SetupChecklist.DnsCheckItem(Snapshot(domains: Forbidden<IReadOnlyList<DomainResponse>>()), TimeZoneInfo.Utc);
        StatusItem failed = SetupChecklist.DnsCheckItem(Snapshot(domains: Failed<IReadOnlyList<DomainResponse>>()), TimeZoneInfo.Utc);

        Assert.Equal((StatusState.NotVisible, "not visible to this key"), (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
    }

    [Fact]
    public void A_pending_record_is_shown_with_the_verify_command_after_it()
    {
        StatusItem item = SetupChecklist.DnsCheckItem(Snapshot(domains: DomainList(WorkspaceFixtures.PendingDomainObject())), TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("waiting for the TXT record", item.Summary);
        Assert.Equal(new DnsRecord(WorkspaceFixtures.TxtHost, "TXT", WorkspaceFixtures.TxtValue), item.DnsRecord);
        Assert.Null(item.Next);
        Assert.Equal(["kyberware domains verify go.example.com"], item.Then!);
    }

    [Fact]
    public void A_pending_record_on_an_active_domain_is_still_shown()
    {
        StatusItem item = SetupChecklist.DnsCheckItem(
            Snapshot(domains: DomainList(WorkspaceFixtures.PendingDomainObject(isActive: true))),
            TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.NotNull(item.DnsRecord);
    }

    [Fact]
    public void A_record_not_in_the_kyberware_form_is_unknown_and_not_shown()
    {
        StatusItem item = SetupChecklist.DnsCheckItem(Snapshot(domains: DomainList(WorkspaceFixtures.UntrustedDomainObject())), TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Unknown, item.State);
        Assert.Equal(
            "could not be read: The server sent a DNS ownership record that is not in the Kyberware form, so it is not shown.",
            item.Summary);
        Assert.Null(item.DnsRecord);
        Assert.Equal("kyberware whoami", item.Next);
        Assert.Null(item.Then);
    }

    [Fact]
    public void A_switched_off_setup_domain_is_checked_after_it_is_switched_on()
    {
        StatusItem item = SetupChecklist.DnsCheckItem(Snapshot(domains: DomainList(WorkspaceFixtures.SwitchedOffDomainObject())), TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Todo, item.State);
        Assert.Equal("after go.example.com is switched on", item.Summary);
        Assert.Null(item.Next);
    }

    [Fact]
    public void A_failed_https_check_fails_with_the_time_of_the_last_check_in_the_local_zone()
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Plus2", TimeSpan.FromHours(2), "Plus2", "Plus2");

        StatusItem item = SetupChecklist.DnsCheckItem(
            Snapshot(domains: DomainList(WorkspaceFixtures.DomainObject(tls: "failed", aasa: "failed", assetlinks: "failed"))),
            zone);

        Assert.Equal(StatusState.Failed, item.State);
        Assert.Equal("https://go.example.com did not answer at the last check, 2026-11-30 11:00", item.Summary);
        Assert.Equal("kyberware domains verify go.example.com", item.Next);
        Assert.Equal(["kyberware domains history go.example.com"], item.Then!);
    }

    [Fact]
    public void A_domain_never_checked_is_to_check()
    {
        StatusItem item = SetupChecklist.DnsCheckItem(Snapshot(domains: DomainList(WorkspaceFixtures.UncheckedDomainObject())), TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Todo, item.State);
        Assert.Equal("go.example.com not checked yet", item.Summary);
        Assert.Equal("kyberware domains verify go.example.com", item.Next);
    }

    [Fact]
    public void A_verified_domain_answers()
    {
        StatusItem item = SetupChecklist.DnsCheckItem(Snapshot(domains: DomainList(WorkspaceFixtures.VerifiedDomainObject())), TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Ok, item.State);
        Assert.Equal("https://go.example.com answers · checked 2026-11-30 09:00", item.Summary);
        Assert.Null(item.DnsRecord);
    }

    // ---------------------------------------------------------------------------------------------
    // App
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void App_not_visible_and_unknown()
    {
        StatusItem forbidden = SetupChecklist.AppItem(Snapshot(apps: Forbidden<IReadOnlyList<AppResponse>>()));
        StatusItem failed = SetupChecklist.AppItem(Snapshot(apps: Failed<IReadOnlyList<AppResponse>>()));

        Assert.Equal((StatusState.NotVisible, "not visible to this key"), (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
    }

    [Fact]
    public void A_platform_without_an_app_on_the_setup_domain_needs_pairing()
    {
        WorkspaceSnapshot snapshot = Snapshot(apps: AppList(
            WorkspaceFixtures.IosAppObject(),
            WorkspaceFixtures.AndroidAppObject(domainIds: [WorkspaceFixtures.OtherDomainId])));

        StatusItem item = SetupChecklist.AppItem(snapshot);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("Android · com.example.shop is not paired with go.example.com", item.Summary);
        Assert.Equal("kyberware apps edit android:com.example.shop --add-domain go.example.com", item.Next);
    }

    [Fact]
    public void Ios_is_named_first_and_one_paired_app_of_a_platform_is_enough()
    {
        WorkspaceSnapshot iosFirst = Snapshot(apps: AppList(
            WorkspaceFixtures.IosAppObject(domainIds: []),
            WorkspaceFixtures.AndroidAppObject(domainIds: [])));
        WorkspaceSnapshot onePaired = Snapshot(apps: AppList(
            WorkspaceFixtures.IosAppObject(domainIds: []),
            WorkspaceFixtures.IosAppObject("com.example.other", WorkspaceFixtures.OtherAppId)));

        Assert.Equal("iOS · com.example.shop is not paired with go.example.com", SetupChecklist.AppItem(iosFirst).Summary);
        Assert.Equal(StatusState.Ok, SetupChecklist.AppItem(onePaired).State);
        Assert.Equal("iOS · com.example.shop, and 1 more", SetupChecklist.AppItem(onePaired).Summary);
    }

    [Fact]
    public void Pairing_is_not_checked_without_a_domain_or_a_domain_list()
    {
        JsonObject unpaired = WorkspaceFixtures.IosAppObject(domainIds: []);

        Assert.Equal(StatusState.Ok, SetupChecklist.AppItem(Snapshot(domains: DomainList(), apps: AppList(unpaired))).State);
        Assert.Equal(
            StatusState.Ok,
            SetupChecklist.AppItem(Snapshot(domains: Forbidden<IReadOnlyList<DomainResponse>>(), apps: AppList(unpaired))).State);
    }

    [Fact]
    public void An_ios_app_without_a_store_page_needs_one()
    {
        WorkspaceSnapshot snapshot = Snapshot(apps: AppList(WorkspaceFixtures.IosAppObject(storeId: null)));

        StatusItem item = SetupChecklist.AppItem(snapshot);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal(
            "iOS · com.example.shop: links cannot send iPhone users to the App Store (no store URL or App Store id)",
            item.Summary);
        Assert.Equal("kyberware apps edit com.example.shop --store-url <url>", item.Next);
    }

    [Fact]
    public void An_app_with_a_server_warning_shows_its_first_warning()
    {
        WorkspaceSnapshot snapshot = Snapshot(apps: AppList(
            WorkspaceFixtures.IosAppObject(),
            WorkspaceFixtures.AndroidAppObject(warnings: [WorkspaceFixtures.UploadKeyWarning, WorkspaceFixtures.NoFingerprintWarning])));

        StatusItem item = SetupChecklist.AppItem(snapshot);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("Android · com.example.shop: " + WorkspaceFixtures.UploadKeyWarning, item.Summary);
        Assert.Equal("kyberware apps get android:com.example.shop", item.Next);
    }

    [Fact]
    public void An_app_whose_bundle_id_holds_shell_syntax_is_named_by_its_id()
    {
        WorkspaceSnapshot snapshot = Snapshot(apps: AppList(WorkspaceFixtures.InjectionAppObject(domainIds: [])));

        StatusItem item = SetupChecklist.AppItem(snapshot);

        Assert.Equal("iOS · " + WorkspaceFixtures.InjectionBundleRevealed + " is not paired with go.example.com", item.Summary);
        Assert.Equal("kyberware apps edit " + WorkspaceFixtures.InjectionAppId + " --add-domain go.example.com", item.Next);
    }

    // ---------------------------------------------------------------------------------------------
    // First link
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void First_link_not_visible_unknown_and_after_the_domain()
    {
        StatusItem forbidden = SetupChecklist.FirstLinkItem(Snapshot(links: Forbidden<IReadOnlyList<LinkResponse>>()));
        StatusItem failed = SetupChecklist.FirstLinkItem(Snapshot(links: Failed<IReadOnlyList<LinkResponse>>()));
        StatusItem noDomain = SetupChecklist.FirstLinkItem(Snapshot(domains: DomainList(), links: LinkList()));

        Assert.Equal((StatusState.NotVisible, "not visible to this key"), (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
        Assert.Equal((StatusState.Todo, "after the domain"), (noDomain.State, noDomain.Summary));
        Assert.Null(noDomain.Next);
    }

    [Fact]
    public void No_link_yet_names_the_create_command()
    {
        StatusItem item = SetupChecklist.FirstLinkItem(Snapshot(links: LinkList()));

        Assert.Equal((StatusState.Todo, "none yet"), (item.State, item.Summary));
        Assert.Equal("kyberware links create <url>", item.Next);
    }

    [Fact]
    public void The_newest_link_is_named_and_more_only_when_a_second_came_back()
    {
        StatusItem one = SetupChecklist.FirstLinkItem(Snapshot(links: LinkList(LinkFixtures.LinkObject())));
        StatusItem two = SetupChecklist.FirstLinkItem(Snapshot(links: LinkList(
            LinkFixtures.LinkObject("winter", LinkFixtures.OtherLinkId),
            LinkFixtures.LinkObject())));

        Assert.Equal((StatusState.Ok, "go.example.com/autumn"), (one.State, one.Summary));
        Assert.Equal((StatusState.Ok, "go.example.com/winter, and more"), (two.State, two.Summary));
    }

    // ---------------------------------------------------------------------------------------------
    // SDK key
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Sdk_key_is_optional_and_not_visible_when_the_apps_or_keys_are_not()
    {
        StatusItem forbidden = SetupChecklist.SdkKeyItem(Snapshot(sdkKey: Forbidden<SdkKeyFinding>()));
        StatusItem notReported = SetupChecklist.SdkKeyItem(Snapshot(sdkKey: NotReported<SdkKeyFinding>()));
        StatusItem failed = SetupChecklist.SdkKeyItem(Snapshot(sdkKey: Failed<SdkKeyFinding>()));

        Assert.Equal((StatusState.NotVisible, "optional · not visible to this key"), (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.NotVisible, "optional · this server does not report them"), (notReported.State, notReported.Summary));
        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
        Assert.True(forbidden.Optional);
        Assert.True(failed.Optional);
    }

    [Fact]
    public void Sdk_key_waits_for_an_app()
    {
        StatusItem item = SetupChecklist.SdkKeyItem(Snapshot(apps: AppList(), sdkKey: NoKey()));

        Assert.Equal((StatusState.Todo, "optional · after the app"), (item.State, item.Summary));
        Assert.Null(item.Next);
        Assert.True(item.Optional);
    }

    [Fact]
    public void Without_an_active_key_the_first_app_gets_the_create_command()
    {
        WorkspaceSnapshot snapshot = Snapshot(
            apps: AppList(WorkspaceFixtures.IosAppObject(), WorkspaceFixtures.AndroidAppObject()),
            sdkKey: NoKey());

        StatusItem item = SetupChecklist.SdkKeyItem(snapshot);

        Assert.Equal((StatusState.Todo, "optional · needed by the Kyberware SDK in your app"), (item.State, item.Summary));
        Assert.Equal("kyberware apps sdk-keys create ios:com.example.shop", item.Next);
    }

    [Fact]
    public void A_found_key_names_its_prefix_and_app()
    {
        WorkspaceSnapshot snapshot = Snapshot(
            apps: AppList(WorkspaceFixtures.IosAppObject(), WorkspaceFixtures.AndroidAppObject()),
            sdkKey: Found(WorkspaceFixtures.AndroidAppObject(), WorkspaceFixtures.OtherSdkPrefix));

        StatusItem item = SetupChecklist.SdkKeyItem(snapshot);

        Assert.Equal((StatusState.Ok, "SdKy5678 for Android · com.example.shop"), (item.State, item.Summary));
        Assert.True(item.Optional);
    }
}
