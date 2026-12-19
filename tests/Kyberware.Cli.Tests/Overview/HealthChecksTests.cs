using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

using static Kyberware.Cli.Tests.Overview.OverviewTestData;

namespace Kyberware.Cli.Tests.Overview;

public sealed class HealthChecksTests
{
    private const string ThirdHost = "aaa.example.net";

    private const string ThirdDomainId = "0193a7c2-0000-7000-8000-00000000d003";

    private const string OtherHost = WorkspaceFixtures.OtherHost;

    private const string OtherDomainId = WorkspaceFixtures.OtherDomainId;

    // ---------------------------------------------------------------------------------------------
    // The whole list
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void An_all_green_workspace_passes_every_check_in_order()
    {
        WorkspaceSnapshot snapshot = Snapshot(
            webhooks: WebhookList(WorkspaceFixtures.WebhookObject()),
            deliveries: DeliveryList(WorkspaceFixtures.DeliveryObject()));

        IReadOnlyList<StatusItem> checks = HealthChecks.Build(snapshot, Now, TimeZoneInfo.Utc);

        Assert.Equal(["domains", "api_keys", "webhooks", "abuse"], checks.Select(check => check.Id));
        Assert.Equal(["Domains", "API keys", "Webhooks", "Abuse"], checks.Select(check => check.Label));
        Assert.Equal(
            ["1 domain passed its last check", "1 active key", "no failed deliveries", "0 new reports"],
            checks.Select(check => check.Summary));
        Assert.All(checks, check => Assert.Equal(StatusState.Ok, check.State));
        Assert.All(checks, check => Assert.False(check.Optional));
    }

    [Fact]
    public void A_snapshot_without_the_health_reads_has_no_checks()
    {
        WorkspaceSnapshot snapshot = Snapshot() with { ApiKeys = null, Webhooks = null, AbuseReports = null };

        Assert.Empty(HealthChecks.Build(snapshot, Now, TimeZoneInfo.Utc));
    }

    // ---------------------------------------------------------------------------------------------
    // Domains
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Domains_not_visible_unknown_and_none()
    {
        StatusItem forbidden = HealthChecks.DomainsItem(Forbidden<IReadOnlyList<DomainResponse>>());
        StatusItem notReported = HealthChecks.DomainsItem(NotReported<IReadOnlyList<DomainResponse>>());
        StatusItem failed = HealthChecks.DomainsItem(Failed<IReadOnlyList<DomainResponse>>());
        StatusItem none = HealthChecks.DomainsItem(DomainList());

        Assert.Equal((StatusState.NotVisible, "not visible to this key"), (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.NotVisible, "this server does not report them"), (notReported.State, notReported.Summary));
        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
        Assert.Equal((StatusState.None, "no domains yet"), (none.State, none.Summary));
    }

    [Fact]
    public void A_failed_association_check_names_the_first_failing_domain_by_host_and_counts_the_others()
    {
        StatusItem item = HealthChecks.DomainsItem(DomainList(
            WorkspaceFixtures.DomainObject(aasa: "failed"),
            WorkspaceFixtures.DomainObject(OtherHost, OtherDomainId, isDefault: false, tls: "failed", assetlinks: "failed")));

        Assert.Equal(StatusState.Failed, item.State);
        Assert.Equal("go.example.com: Apple file failed at the last check, and 1 more domain", item.Summary);
        Assert.Equal("kyberware domains verify go.example.com", item.Next);
    }

    [Fact]
    public void Several_failed_kinds_are_joined_with_and()
    {
        StatusItem item = HealthChecks.DomainsItem(DomainList(
            WorkspaceFixtures.DomainObject(tls: "failed", aasa: "failed"),
            WorkspaceFixtures.DomainObject(OtherHost, OtherDomainId, isDefault: false, aasa: "failed"),
            WorkspaceFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: false, assetlinks: "failed")));

        Assert.Equal("aaa.example.net: Android file failed at the last check, and 2 more domains", item.Summary);
        Assert.Equal(
            "go.example.com: HTTPS and Apple file failed at the last check",
            HealthChecks.DomainsItem(DomainList(WorkspaceFixtures.DomainObject(tls: "failed", aasa: "failed"))).Summary);
    }

    [Fact]
    public void A_tolerated_warning_needs_attention()
    {
        StatusItem one = HealthChecks.DomainsItem(DomainList(WorkspaceFixtures.DomainObject(assetlinks: "warning")));
        StatusItem two = HealthChecks.DomainsItem(DomainList(WorkspaceFixtures.DomainObject(aasa: "warning", assetlinks: "warning")));

        Assert.Equal((StatusState.Attention, "go.example.com: Android file has a warning"), (one.State, one.Summary));
        Assert.Equal((StatusState.Attention, "go.example.com: Apple file and Android file have warnings"), (two.State, two.Summary));
        Assert.Equal("kyberware domains verify go.example.com", one.Next);
    }

    [Fact]
    public void An_inactive_domain_with_stale_failures_is_only_switched_off()
    {
        StatusItem item = HealthChecks.DomainsItem(DomainList(
            WorkspaceFixtures.DomainObject(isActive: false, tls: "failed", aasa: "failed", assetlinks: "failed")));

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("go.example.com is switched off", item.Summary);
        Assert.Equal("kyberware domains edit go.example.com --activate", item.Next);
    }

    [Fact]
    public void A_failure_on_an_active_domain_wins_over_a_switched_off_one()
    {
        StatusItem item = HealthChecks.DomainsItem(DomainList(
            WorkspaceFixtures.SwitchedOffDomainObject(ThirdHost, ThirdDomainId, isDefault: false),
            WorkspaceFixtures.DomainObject(aasa: "failed")));

        Assert.Equal(StatusState.Failed, item.State);
        Assert.Equal("go.example.com: Apple file failed at the last check", item.Summary);
    }

    [Fact]
    public void Domains_waiting_for_dns_or_never_checked_are_to_check()
    {
        StatusItem waiting = HealthChecks.DomainsItem(DomainList(WorkspaceFixtures.PendingDomainObject()));
        StatusItem two = HealthChecks.DomainsItem(DomainList(
            WorkspaceFixtures.UncheckedDomainObject(OtherHost, OtherDomainId, isDefault: false),
            WorkspaceFixtures.PendingDomainObject(),
            WorkspaceFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: false)));

        Assert.Equal((StatusState.Todo, "go.example.com not checked yet"), (waiting.State, waiting.Summary));
        Assert.Equal("kyberware domains verify go.example.com", waiting.Next);
        Assert.Equal((StatusState.Todo, "go.example.com not checked yet, and 1 more"), (two.State, two.Summary));
    }

    [Fact]
    public void Passed_domains_are_counted()
    {
        StatusItem two = HealthChecks.DomainsItem(DomainList(
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.VerifiedDomainObject(OtherHost, OtherDomainId, isDefault: false)));

        Assert.Equal((StatusState.Ok, "2 domains passed their last checks"), (two.State, two.Summary));
        Assert.Null(two.Next);
    }

    // ---------------------------------------------------------------------------------------------
    // API keys
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Api_keys_not_visible_and_unknown()
    {
        StatusItem forbidden = HealthChecks.ApiKeysItem(Forbidden<IReadOnlyList<ApiKeyResponse>>(), Now, TimeZoneInfo.Utc);
        StatusItem notReported = HealthChecks.ApiKeysItem(NotReported<IReadOnlyList<ApiKeyResponse>>(), Now, TimeZoneInfo.Utc);
        StatusItem failed = HealthChecks.ApiKeysItem(Failed<IReadOnlyList<ApiKeyResponse>>(), Now, TimeZoneInfo.Utc);

        Assert.Equal(
            (StatusState.NotVisible, "this key may not see them (needs an admin or owner key with keys:read)"),
            (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.NotVisible, "this server does not report them"), (notReported.State, notReported.Summary));
        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
    }

    [Fact]
    public void Owner_keys_that_all_expire_within_14_days_fail()
    {
        StatusItem item = HealthChecks.ApiKeysItem(
            KeyList(
                WorkspaceFixtures.InUseKeyObject(expiresAt: "2026-12-10T12:00:00+00:00"),
                WorkspaceFixtures.ScopedOwnerKeyObject(),
                WorkspaceFixtures.EditorKeyObject()),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Failed, item.State);
        Assert.Equal(
            "every owner key that can manage API keys expires by 2026-12-10 12:00; after that nobody can create or revoke API keys",
            item.Summary);
        Assert.Equal("kyberware keys create --name <name> --role owner --expires-in 90d", item.Next);
        Assert.Null(item.Then);
    }

    [Fact]
    public void An_owner_key_that_expires_later_keeps_key_management_alive()
    {
        StatusItem item = HealthChecks.ApiKeysItem(
            KeyList(
                WorkspaceFixtures.InUseKeyObject(expiresAt: "2026-12-10T12:00:00+00:00"),
                WorkspaceFixtures.ApiKeyObject("spare", "SpAr0001", "owner", WorkspaceFixtures.NumberedId(1), expiresAt: "2027-06-01T00:00:00+00:00")),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("1 key expires within 14 days: laptop", item.Summary);
        Assert.Equal("kyberware keys list", item.Next);
    }

    [Fact]
    public void The_bootstrap_key_needs_replacing()
    {
        StatusItem item = HealthChecks.ApiKeysItem(
            KeyList(WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.BootstrapKeyObject()),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("root-bootstrap is an Owner key without expiry", item.Summary);
        Assert.Equal("kyberware keys create --name <name> --role owner --expires-in 90d", item.Next);
        Assert.Equal(["kyberware login", "kyberware keys revoke root-bootstrap"], item.Then!);
    }

    [Fact]
    public void Owner_keys_expiring_soon_fail_also_when_one_of_them_is_named_root_bootstrap()
    {
        StatusItem item = HealthChecks.ApiKeysItem(
            KeyList(
                WorkspaceFixtures.InUseKeyObject(expiresAt: "2026-12-05T12:00:00+00:00"),
                WorkspaceFixtures.BootstrapKeyObject(expiresAt: "2026-12-03T12:00:00+00:00")),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Failed, item.State);
        Assert.Contains("expires by 2026-12-05 12:00", item.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Keys_expiring_within_14_days_are_named()
    {
        StatusItem item = HealthChecks.ApiKeysItem(
            KeyList(
                WorkspaceFixtures.InUseKeyObject(),
                WorkspaceFixtures.ApiKeyObject("ci-a", "CiAa0001", "editor", WorkspaceFixtures.NumberedId(1), expiresAt: "2026-12-14T12:00:00+00:00"),
                WorkspaceFixtures.ApiKeyObject("ci-b", "CiBb0001", "viewer", WorkspaceFixtures.NumberedId(2), expiresAt: "2026-12-02T12:00:00+00:00"),
                WorkspaceFixtures.ApiKeyObject("later", "LaTe0001", "viewer", WorkspaceFixtures.NumberedId(3), expiresAt: "2026-12-16T12:00:00+00:00"),
                WorkspaceFixtures.ExpiredKeyObject()),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal(StatusState.Attention, item.State);
        Assert.Equal("2 keys expire within 14 days: ci-a, ci-b", item.Summary);
    }

    [Fact]
    public void Active_keys_are_counted_without_expired_ones()
    {
        StatusItem two = HealthChecks.ApiKeysItem(
            KeyList(WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.EditorKeyObject(), WorkspaceFixtures.ExpiredKeyObject()),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal((StatusState.Ok, "2 active keys"), (two.State, two.Summary));
        Assert.Null(two.Next);
    }

    // ---------------------------------------------------------------------------------------------
    // Webhooks
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Webhooks_not_visible_unknown_and_none()
    {
        StatusItem forbidden = HealthChecks.WebhooksItem(Forbidden<IReadOnlyList<WebhookResponse>>(), null);
        StatusItem notReported = HealthChecks.WebhooksItem(NotReported<IReadOnlyList<WebhookResponse>>(), null);
        StatusItem failed = HealthChecks.WebhooksItem(Failed<IReadOnlyList<WebhookResponse>>(), null);
        StatusItem none = HealthChecks.WebhooksItem(WebhookList(), null);
        StatusItem onlyInactive = HealthChecks.WebhooksItem(WebhookList(WorkspaceFixtures.WebhookObject(isActive: false)), null);

        Assert.Equal(
            (StatusState.NotVisible, "this key may not see them (needs an admin or owner key with keys:read)"),
            (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.NotVisible, "this server does not report them"), (notReported.State, notReported.Summary));
        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
        Assert.Equal((StatusState.None, "none set up"), (none.State, none.Summary));
        Assert.Equal((StatusState.None, "none set up"), (onlyInactive.State, onlyInactive.Summary));
    }

    [Fact]
    public void Deliveries_that_could_not_be_read_make_the_check_unknown_or_not_visible()
    {
        StatusItem failed = HealthChecks.WebhooksItem(
            WebhookList(WorkspaceFixtures.WebhookObject()),
            Failed<IReadOnlyList<WebhookDeliveryResponse>>());
        StatusItem forbidden = HealthChecks.WebhooksItem(
            WebhookList(WorkspaceFixtures.WebhookObject()),
            Forbidden<IReadOnlyList<WebhookDeliveryResponse>>());

        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
        Assert.Equal(StatusState.NotVisible, forbidden.State);
    }

    [Fact]
    public void Given_up_deliveries_fail()
    {
        StatusItem one = HealthChecks.WebhooksItem(
            WebhookList(WorkspaceFixtures.WebhookObject()),
            DeliveryList(WorkspaceFixtures.DeadDeliveryObject(1), WorkspaceFixtures.DeliveryObject(2), WorkspaceFixtures.RetryingDeliveryObject(3)));
        StatusItem two = HealthChecks.WebhooksItem(
            WebhookList(WorkspaceFixtures.WebhookObject()),
            DeliveryList(WorkspaceFixtures.DeadDeliveryObject(1), WorkspaceFixtures.DeadDeliveryObject(2)));

        Assert.Equal((StatusState.Failed, "1 delivery was given up, among the newest 3"), (one.State, one.Summary));
        Assert.Equal("kyberware webhooks deliveries list", one.Next);
        Assert.Equal((StatusState.Failed, "2 deliveries were given up, among the newest 2"), (two.State, two.Summary));
    }

    [Fact]
    public void Deliveries_waiting_for_a_retry_need_attention()
    {
        StatusItem one = HealthChecks.WebhooksItem(
            WebhookList(WorkspaceFixtures.WebhookObject()),
            DeliveryList(WorkspaceFixtures.RetryingDeliveryObject(1), WorkspaceFixtures.DeliveryObject(2, status: "pending")));
        StatusItem two = HealthChecks.WebhooksItem(
            WebhookList(WorkspaceFixtures.WebhookObject()),
            DeliveryList(WorkspaceFixtures.RetryingDeliveryObject(1), WorkspaceFixtures.RetryingDeliveryObject(2)));

        Assert.Equal((StatusState.Attention, "1 delivery failed and will be retried"), (one.State, one.Summary));
        Assert.Equal("kyberware webhooks deliveries list", one.Next);
        Assert.Equal((StatusState.Attention, "2 deliveries failed and will be retried"), (two.State, two.Summary));
    }

    [Fact]
    public void A_dead_delivery_of_a_switched_off_webhook_is_not_counted()
    {
        StatusItem item = HealthChecks.WebhooksItem(
            WebhookList(WorkspaceFixtures.WebhookObject(), WorkspaceFixtures.WebhookObject(WorkspaceFixtures.OtherWebhookId, isActive: false)),
            DeliveryList(
                WorkspaceFixtures.DeadDeliveryObject(1, WorkspaceFixtures.OtherWebhookId),
                WorkspaceFixtures.DeadDeliveryObject(2, WorkspaceFixtures.NumberedId(99)),
                WorkspaceFixtures.DeliveryObject(3)));

        Assert.Equal((StatusState.Ok, "no failed deliveries"), (item.State, item.Summary));
        Assert.Null(item.Next);
    }

    // ---------------------------------------------------------------------------------------------
    // Abuse
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Abuse_not_visible_and_unknown()
    {
        StatusItem forbidden = HealthChecks.AbuseItem(Forbidden<IReadOnlyList<AbuseReportDetailResponse>>());
        StatusItem notReported = HealthChecks.AbuseItem(NotReported<IReadOnlyList<AbuseReportDetailResponse>>());
        StatusItem failed = HealthChecks.AbuseItem(Failed<IReadOnlyList<AbuseReportDetailResponse>>());

        Assert.Equal((StatusState.NotVisible, "this key may not see them (needs a key with links:read)"), (forbidden.State, forbidden.Summary));
        Assert.Equal((StatusState.NotVisible, "this server does not report them"), (notReported.State, notReported.Summary));
        Assert.Equal((StatusState.Unknown, FailedText), (failed.State, failed.Summary));
    }

    [Theory]
    [InlineData(0, "ok", "0 new reports")]
    [InlineData(1, "attention", "1 new report")]
    [InlineData(7, "attention", "7 new reports")]
    [InlineData(199, "attention", "199 new reports")]
    [InlineData(200, "attention", "200 or more new reports")]
    public void New_abuse_reports_are_counted(int count, string state, string summary)
    {
        StatusItem item = HealthChecks.AbuseItem(ReportList(count));

        Assert.Equal(state, StatusItemView.StateName(item.State));
        Assert.Equal(summary, item.Summary);
        Assert.Equal(count == 0 ? null : "kyberware abuse reports", item.Next);
    }
}
