using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Npgsql;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// Every administrative operation of the management API and the audit entry that records it, made in one
/// database transaction against a real PostgreSQL.
/// </summary>
/// <remarks>
/// An entry written after the commit of its change can be lost: to an error, to a caller that hangs up, or
/// to a restart. The change is then in the database and the trail cannot say who made it. So a refused
/// entry has to undo the change, and a replay after a transient error has to write both exactly once.
/// </remarks>
public sealed class AuditTransactionTests(AuditedControlPlane control) : IClassFixture<AuditedControlPlane>
{
    private const string Target = "https://example.com/";

    /// <summary>
    /// The operations, by name. Each one prepares rows of its own and returns the call that changes them.
    /// </summary>
    private static readonly Dictionary<string, Operation> Operations = new(StringComparer.Ordinal)
    {
        ["an API key is issued"] = new(AuditActions.ApiKeyCreated, static c =>
            Post("/api/v1/api-keys", """{"name": "ci", "role": "viewer"}""")),
        ["an API key is revoked"] = new(AuditActions.ApiKeyRevoked, static async c =>
            await Delete("/api/v1/api-keys/", await c.InsertAsync(
                """
                INSERT INTO api_keys (tenant_id, name, prefix, hash, role)
                VALUES ($1, 'old', $2, '\x00', 'viewer')
                RETURNING id
                """,
                c.TenantId,
                c.Unique("prefix")))),

        ["an application is registered"] = new(AuditActions.AppCreated, static c =>
            Post("/api/v1/apps", $$"""{"platform": "android", "bundle_id": "com.example.{{c.Unique("app").Replace('-', '_')}}", "domain_ids": ["{{c.DomainId}}"]}""")),
        ["an application is changed"] = new(AuditActions.AppUpdated, static async c =>
        {
            (Guid paired, _) = await DomainAsync(c);
            (Guid wanted, _) = await DomainAsync(c);

            return await Patch("/api/v1/apps/", await AppAsync(c, paired), $$"""{"store_id": "id1", "domain_ids": ["{{wanted}}"]}""");
        }),
        ["an application is removed"] = new(AuditActions.AppDeleted, static async c =>
            await Delete("/api/v1/apps/", await AppAsync(c, c.DomainId))),
        ["an SDK key is issued"] = new(AuditActions.SdkKeyCreated, static async c =>
            await Post("/api/v1/apps/" + await AppAsync(c, domainId: null) + "/sdk-keys", "{}")),
        ["an SDK key is revoked"] = new(AuditActions.SdkKeyRevoked, static async c =>
        {
            Guid app = await AppAsync(c, domainId: null);

            return await Delete("/api/v1/apps/" + app + "/sdk-keys/", await c.InsertAsync(
                "INSERT INTO sdk_keys (tenant_id, app_id, key_prefix, hash) VALUES ($1, $2, $3, '\\x00') RETURNING id",
                c.TenantId,
                app,
                c.Unique("prefix")));
        }),

        ["a domain is registered"] = new(AuditActions.DomainCreated, static c =>
            Post("/api/v1/domains", $$"""{"host": "{{TestSeed.UniqueHost("registered")}}"}""")),
        ["a domain takes its host from an unverified domain"] = new(AuditActions.DomainCreated, static async c =>
        {
            string host = TestSeed.UniqueHost("claimed");
            (Guid squatter, _) = await c.TenantWithDomainAsync();
            Guid claim = await TestSeed.DomainAsync(c.Database, squatter, host, isActive: false);
            _ = await TestSeed.LinkAsync(c.Database, squatter, claim, c.Unique("link"), Target);
            c.PublishOwnership(c.TenantId, host);

            return await Post("/api/v1/domains", $$"""{"host": "{{host}}"}""");
        }),
        ["a domain is changed"] = new(AuditActions.DomainUpdated, static async c =>
            await Patch("/api/v1/domains/", (await DomainAsync(c)).Id, """{"consent_mode_override": "off"}""")),
        ["a domain is removed"] = new(AuditActions.DomainDeleted, static async c =>
            await Delete("/api/v1/domains/", (await DomainAsync(c)).Id)),
        ["the ownership of a domain is proven"] = new(AuditActions.DomainOwnershipVerified, static async c =>
            await Post("/api/v1/domains/" + await UnprovenDomainAsync(c) + "/verify-ownership")),
        ["the ownership of a domain is proven by its check"] = new(AuditActions.DomainOwnershipVerified, static async c =>
            await Post("/api/v1/domains/" + await UnprovenDomainAsync(c) + "/verify")),
        ["a domain is checked"] = new(AuditActions.DomainVerified, static async c =>
        {
            (Guid domain, _) = await DomainAsync(c);
            _ = await Sql.ExecuteAsync(
                c.Database.DataSource,
                "UPDATE domains SET ownership_verified_at = now() WHERE id = $1",
                [domain]);

            return await Post("/api/v1/domains/" + domain + "/verify");
        }),

        ["a link is created"] = new(AuditActions.LinkCreated, static c =>
            Post("/api/v1/links", $$"""{"domain_id": "{{c.DomainId}}", "slug": "{{c.Unique("created")}}", "target_url": "{{Target}}"}""")),
        ["a link is changed"] = new(AuditActions.LinkUpdated, static async c =>
            await Patch("/api/v1/links/", await LinkAsync(c), """{"title": "Changed"}""")),
        ["a link is archived"] = new(AuditActions.LinkArchived, static async c =>
            await Post("/api/v1/links/" + await LinkAsync(c) + "/archive")),
        ["a link is deleted"] = new(AuditActions.LinkDeleted, static async c =>
            await Delete("/api/v1/links/", await LinkAsync(c))),
        ["a campaign is created"] = new(AuditActions.CampaignCreated, static c =>
            Post("/api/v1/campaigns", """{"name": "Spring"}""")),
        ["a campaign is changed"] = new(AuditActions.CampaignUpdated, static async c =>
            await Patch("/api/v1/campaigns/", await CampaignAsync(c), """{"name": "Summer", "tags": ["summer"]}""")),
        ["a campaign is removed"] = new(AuditActions.CampaignDeleted, static async c =>
            await Delete("/api/v1/campaigns/", await CampaignAsync(c))),

        ["a tenant is provisioned"] = new(AuditActions.TenantCreated, static c =>
            Post("/api/v1/tenants", $$"""{"slug": "{{c.Unique("customer")}}", "name": "Customer"}""")),
        ["a tenant is changed"] = new(AuditActions.TenantUpdated, static async c =>
            await Patch("/api/v1/tenants/", (await c.TenantWithDomainAsync()).TenantId, """{"consent_mode": "off", "status": "suspended"}""")),
        ["a tenant changes itself"] = new(AuditActions.TenantUpdated, static async c =>
        {
            string? mode = await Sql.ScalarAsync<string>(c.Database.DataSource, "SELECT consent_mode FROM tenants WHERE id = $1", [c.TenantId]);

            return await Patch(
                "/api/v1/tenants/", "me", $$"""{"name": "{{c.Unique("renamed")}}", "consent_mode": "{{(mode == "off" ? "full" : "off")}}"}""");
        }),
        ["a tenant is deactivated"] = new(AuditActions.TenantDeleted, static async c =>
            await Delete("/api/v1/tenants/", (await c.TenantWithDomainAsync()).TenantId)),

        ["a webhook is registered"] = new("webhook.created", static c =>
            Post("/api/v1/webhooks", """{"url": "https://example.com/new", "event_types": ["link.created"]}""")),
        ["a webhook is switched off"] = new("webhook.deactivated", static async c =>
            await Delete("/api/v1/webhooks/", await c.SubscriptionAsync(c.TenantId))),
        ["one webhook delivery is replayed"] = new(AuditActions.WebhookDeliveryReplayed, static async c =>
            await Post("/api/v1/webhooks/deliveries/" + (await DeadDeliveryAsync(c)).Id + "/replay")),
        ["the dead webhook deliveries are replayed"] = new(AuditActions.WebhookDeliveryReplayed, static async c =>
            await Post("/api/v1/webhooks/deliveries/replay-dead?subscription_id=" + (await DeadDeliveryAsync(c)).SubscriptionId)),

        ["a link is reported"] = new("abuse_report.received", static async c =>
        {
            (Guid customer, Guid domain) = await c.TenantWithDomainAsync();
            string? host = await Sql.ScalarAsync<string>(c.Database.DataSource, "SELECT host::text FROM domains WHERE id = $1", [domain]);
            string slug = c.Unique("reported");
            _ = await TestSeed.LinkAsync(c.Database, customer, domain, slug, Target);

            return await Post("/abuse-reports", $$"""{"url": "https://{{host}}/{{slug}}", "reason": "phishing"}""");
        }),
        ["a report is decided"] = new("abuse_report.decided", static async c =>
        {
            (Guid customer, long link) = await CustomerLinkAsync(c);
            Guid report = await c.InsertAsync(
                "INSERT INTO abuse_reports (link_id, tenant_id, reason) VALUES ($1, $2, 'phishing') RETURNING id",
                link,
                customer);

            return await Post("/api/v1/admin/abuse-reports/" + report + "/decision", """{"status": "confirmed", "resolution_note": "Verified."}""");
        }),
        ["a link is quarantined"] = new("link.quarantined", static async c =>
            await Post(QuarantinePath((await CustomerLinkAsync(c)).LinkId), """{"reason": "Confirmed phishing."}""")),
        ["a link is released"] = new("link.released", static async c =>
        {
            (_, long link) = await CustomerLinkAsync(c, quarantined: true);

            return await Post(QuarantinePath(link) + "/release", """{"reason": "Appeal upheld."}""");
        }),

        ["an installation is erased"] = new(AuditActions.PrivacyInstallErased, static async c =>
        {
            string installId = c.Unique("install");
            Guid install = await TestSeed.InstallAsync(c.Database, c.TenantId, await AppAsync(c, domainId: null), installId);
            _ = await TestSeed.AttributionAsync(c.Database, c.TenantId, install, clickId: null, linkId: null, "none", 0m);

            return new ManagementCall(HttpMethod.Delete, "/api/v1/privacy/installs/" + installId);
        }),
    };

    /// <summary>The names of the operations.</summary>
    public static TheoryData<string> Names => [.. Operations.Keys];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [RequiresDockerTheory]
    [MemberData(nameof(Names))]
    public async Task AChangeWhoseEntryIsRefused_IsNotMade(string name)
    {
        Operation operation = Operations[name];
        ManagementCall call = await operation.Prepare(control);
        IReadOnlyList<string> before = await control.StateAsync();

        await using (await RefuseEntriesAsync(operation.Action))
        {
            using HttpResponseMessage refused = await control.SendAsync(call, Ct);
            Assert.Equal(HttpStatusCode.InternalServerError, refused.StatusCode);
        }

        Assert.Equal(before, await control.StateAsync());

        // The same call again, now that the trail takes entries. It shows that the call does change
        // something, and that the refused attempt left nothing in its way.
        long entries = await control.EntriesAsync(operation.Action);
        control.Invalidations.Clear();

        using HttpResponseMessage made = await control.SendAsync(call, Ct);
        Assert.True(made.IsSuccessStatusCode, await made.Content.ReadAsStringAsync(Ct));

        IReadOnlyList<string> after = await control.StateAsync();
        Assert.NotEqual(before, after);
        Assert.Equal(entries + 1, await control.EntriesAsync(operation.Action));

        // A cache told before the commit is free to load the old row again. An operation made of two
        // changes tells it twice, and only the last time everything has to be there.
        Assert.All(control.Invalidations, seen => Assert.NotEqual(before, seen));
        Assert.Equal(after, control.Invalidations.LastOrDefault(after));
    }

    [RequiresDockerTheory]
    [MemberData(nameof(Names))]
    public async Task AChangeThatIsReplayed_IsMadeAndRecordedOnce(string name)
    {
        Operation operation = Operations[name];

        IReadOnlyList<string> undisturbed = await RowsAddedByAsync(operation);

        await using (await WriteFault.FailFirstInsertAsync(
            control.Database.DataSource,
            "audit_log",
            EntriesOf(operation.Action),
            PostgresErrorCodes.DeadlockDetected,
            Ct))
        {
            Assert.Equal(undisturbed, await RowsAddedByAsync(operation));
        }
    }

    /// <summary>
    /// The change of a link takes several writes. A deadlock on any of them has to repeat all of them: EF
    /// Core reports it as the same exception as a version conflict, and a writer that took it for one
    /// would read the link it has just changed itself, find nothing left to do, and commit the change
    /// without its history, its event and its entry.
    /// </summary>
    /// <param name="name">The operation.</param>
    /// <param name="table">The table whose first insert fails.</param>
    [RequiresDockerTheory]
    [InlineData("a link is quarantined", "link_versions")]
    [InlineData("a link is quarantined", "webhook_deliveries")]
    [InlineData("a link is released", "link_versions")]
    [InlineData("a link is changed", "link_versions")]
    [InlineData("a link is created", "webhook_deliveries")]
    public async Task AChangeThatFailsHalfway_IsReplayedAsAWhole(string name, string table)
    {
        Operation operation = Operations[name];
        IReadOnlyList<string> undisturbed = await RowsAddedByAsync(operation);
        Assert.Contains("audit_log +1", undisturbed);
        Assert.Contains(undisturbed, static line => line.StartsWith("webhook_deliveries +", StringComparison.Ordinal));

        await using (await WriteFault.FailFirstInsertAsync(
            control.Database.DataSource,
            table,
            "true",
            PostgresErrorCodes.DeadlockDetected,
            Ct))
        {
            Assert.Equal(undisturbed, await RowsAddedByAsync(operation));
        }
    }

    [RequiresDockerFact]
    public async Task AQuarantineThatAnEditOvertakes_StillWithdrawsTheLink_AndIsRecordedOnce()
    {
        (Guid customer, long linkId) = await CustomerLinkAsync(control);

        using HttpResponseMessage response = await OvertakenByAnEditAsync(
            linkId,
            await Post(QuarantinePath(linkId), """{"reason": "Confirmed phishing."}"""));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("3|overtaken|true", await LinkStateAsync(linkId));
        Assert.Equal(["link.quarantined"], await ActionsAsync(customer, linkId));
    }

    [RequiresDockerFact]
    public async Task AnEditThatAnotherEditOvertakes_IsRefused_AndNotRecorded()
    {
        long linkId = await LinkAsync(control);

        using HttpResponseMessage response = await OvertakenByAnEditAsync(
            linkId,
            await Patch("/api/v1/links/", linkId, """{"title": "Changed"}"""));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("2|overtaken|false", await LinkStateAsync(linkId));
        Assert.Empty(await ActionsAsync(control.TenantId, linkId));
    }

    [RequiresDockerFact]
    public async Task ACallerThatHangsUpBeforeTheEntryIsStored_LeavesTheLinkInService()
    {
        ManagementCall call = await Operations["a link is quarantined"].Prepare(control);
        IReadOnlyList<string> before = await control.StateAsync();
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await using (NpgsqlConnection blocker = await control.Database.DataSource.OpenConnectionAsync(Ct))
        await using (NpgsqlTransaction transaction = await blocker.BeginTransactionAsync(Ct))
        {
            await using (NpgsqlCommand command = new("LOCK TABLE audit_log IN SHARE ROW EXCLUSIVE MODE", blocker, transaction))
            {
                _ = await command.ExecuteNonQueryAsync(Ct);
            }

            Task<HttpResponseMessage> quarantine = control.SendAsync(call, caller.Token);
            await UntilWaitingAsync("the entry to wait for the lock");

            await caller.CancelAsync();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => quarantine);
            await Eventually.TrueAsync(async () => !await WaitingAsync(), "the control plane to give up", Ct);
        }

        Assert.Equal(before, await control.StateAsync());
    }

    /// <summary>
    /// A caller that hangs up cannot know that the change is stored. The caches must be told all the same, or they keep the
    /// old consent mode, or a link that is in quarantine now, until their entries expire. And the caller that asks again with
    /// its key gets the whole answer.
    /// </summary>
    /// <param name="name">The operation. One that makes two changes is not here: a caller can stop it between them.</param>
    /// <param name="keepsItsAnswer">Whether the route takes an <c>Idempotency-Key</c>.</param>
    [RequiresDockerTheory]
    [InlineData("an application is registered", true)]
    [InlineData("an application is changed", true)]
    [InlineData("an application is removed", true)]
    [InlineData("a domain is registered", true)]
    [InlineData("a domain takes its host from an unverified domain", true)]
    [InlineData("a domain is changed", true)]
    [InlineData("a domain is removed", true)]
    [InlineData("the ownership of a domain is proven", false)]
    [InlineData("a domain is checked", false)]
    [InlineData("a link is created", true)]
    [InlineData("a link is changed", true)]
    [InlineData("a link is archived", true)]
    [InlineData("a link is deleted", true)]
    [InlineData("a link is quarantined", false)]
    [InlineData("a link is released", false)]
    [InlineData("a tenant is changed", true)]
    [InlineData("a tenant changes itself", true)]
    [InlineData("a tenant is deactivated", true)]
    public async Task ACallerThatHangsUpAfterTheChangeIsStored_DoesNotKeepItFromTheCaches(string name, bool keepsItsAnswer)
    {
        control.Invalidations.Clear();
        using HttpResponseMessage undisturbed = await control.SendAsync(await Operations[name].Prepare(control), Ct);
        string whole = await undisturbed.Content.ReadAsStringAsync(Ct);
        Assert.True(undisturbed.IsSuccessStatusCode, whole);
        int told = control.Invalidations.Count;
        Assert.NotEqual(0, told);

        ManagementCall call = await Operations[name].Prepare(control) with { IdempotencyKey = Guid.NewGuid().ToString() };
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        control.Invalidations.Clear();
        control.DuringInvalidation.Enqueue(caller.CancelAsync);

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => control.SendAsync(call, caller.Token));

        await Eventually.TrueAsync(
            () => Task.FromResult(control.Invalidations.Count == told),
            "the caches to be told about the whole change",
            Ct,
            TimeSpan.FromMinutes(1));

        if (!keepsItsAnswer)
        {
            return;
        }

        HttpStatusCode status = default;
        string answer = string.Empty;
        await Eventually.TrueAsync(
            async () =>
            {
                using HttpResponseMessage repeated = await control.SendAsync(call, Ct);
                status = repeated.StatusCode;
                answer = await repeated.Content.ReadAsStringAsync(Ct);

                return status != HttpStatusCode.Conflict;
            },
            "the first attempt to end",
            Ct,
            TimeSpan.FromMinutes(1));

        Assert.Equal(undisturbed.StatusCode, status);
        Assert.Equal(told, control.Invalidations.Count);
        Assert.Equal(whole.Length == 0, answer.Length == 0);

        if (call.Json is not null)
        {
            using JsonDocument wanted = JsonDocument.Parse(call.Json);
            using JsonDocument stored = JsonDocument.Parse(answer);
            Assert.All(wanted.RootElement.EnumerateObject(), member => Assert.True(
                JsonElement.DeepEquals(member.Value, stored.RootElement.GetProperty(member.Name)), member.Name));
        }
    }

    /// <summary>
    /// The first call can have failed to reach the caches. The same values once more must tell them again, although they
    /// change nothing.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("a link is quarantined")]
    [InlineData("a link is released")]
    [InlineData("a tenant is changed")]
    [InlineData("a tenant changes itself")]
    public async Task AChangeToTheStoredValues_TellsTheCachesAgain_AndIsNotRecorded(string name)
    {
        Operation operation = Operations[name];
        ManagementCall call = await operation.Prepare(control);
        control.Invalidations.Clear();
        using HttpResponseMessage first = await control.SendAsync(call, Ct);
        Assert.True(first.IsSuccessStatusCode, await first.Content.ReadAsStringAsync(Ct));
        int told = control.Invalidations.Count;
        Assert.True(told > 1, "The caches are told about the tenant, and about its link or each of its hosts.");

        long entries = await control.EntriesAsync(operation.Action);
        control.Invalidations.Clear();

        using HttpResponseMessage second = await control.SendAsync(call, Ct);

        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(told, control.Invalidations.Count);
        Assert.Equal(entries, await control.EntriesAsync(operation.Action));
    }

    /// <summary>An error in the answer would deny a change that is stored.</summary>
    [RequiresDockerTheory]
    [InlineData("an application is changed")]
    [InlineData("a domain is registered")]
    [InlineData("a domain is changed")]
    [InlineData("a domain is removed")]
    [InlineData("the ownership of a domain is proven")]
    [InlineData("a domain is checked")]
    [InlineData("a link is created")]
    [InlineData("a link is changed")]
    [InlineData("a link is archived")]
    [InlineData("a link is deleted")]
    [InlineData("a link is quarantined")]
    [InlineData("a link is released")]
    [InlineData("a tenant is changed")]
    [InlineData("a tenant changes itself")]
    [InlineData("a tenant is deactivated")]
    public async Task ACacheThatFails_DoesNotMakeAStoredChangeFail_AndTheOthersAreTold(string name)
    {
        control.Invalidations.Clear();
        using HttpResponseMessage undisturbed = await control.SendAsync(await Operations[name].Prepare(control), Ct);
        Assert.True(undisturbed.IsSuccessStatusCode, await undisturbed.Content.ReadAsStringAsync(Ct));
        int told = control.Invalidations.Count;

        ManagementCall call = await Operations[name].Prepare(control);
        control.Invalidations.Clear();
        control.DuringInvalidation.Enqueue(NoAnswer);

        using HttpResponseMessage response = await control.SendAsync(call, Ct);

        Assert.Empty(control.DuringInvalidation);
        Assert.Equal(undisturbed.StatusCode, response.StatusCode);
        Assert.Equal(told - 1, control.Invalidations.Count);
    }

    /// <summary>A Valkey that is gone takes seconds to fail each call, and a tenant can have thousands of hosts.</summary>
    /// <param name="calls">The calls for the tenant and its hosts in their order, <c>x</c> for one that fails.</param>
    /// <param name="made">How many of them are made.</param>
    [RequiresDockerTheory]
    [InlineData("x.x.x.", 6)]
    [InlineData("xxxxxx", 3)]
    public async Task CachesThatDoNotAnswer_AreNotAskedForEachHost(string calls, int made)
    {
        (Guid customer, _) = await control.TenantWithDomainAsync();

        for (int hosts = 1; hosts < calls.Length - 1; hosts++)
        {
            _ = await TestSeed.DomainAsync(control.Database, customer, TestSeed.UniqueHost("told"));
        }

        control.Invalidations.Clear();

        foreach (char call in calls)
        {
            control.DuringInvalidation.Enqueue(call == 'x' ? NoAnswer : static () => Task.CompletedTask);
        }

        using HttpResponseMessage response = await control.SendAsync(
            await Patch("/api/v1/tenants/", customer, """{"consent_mode": "off"}"""), Ct);
        int notMade = control.DuringInvalidation.Count;
        control.DuringInvalidation.Clear();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(made, calls.Length - notMade);
    }

    /// <summary>It can take a while to tell the caches about every host. The keys of the tenant must not work in the meantime.</summary>
    [RequiresDockerTheory]
    [InlineData("a tenant is changed")]
    [InlineData("a tenant is deactivated")]
    public async Task ATenantThatIsSuspendedOrDeleted_IsLockedOutBeforeTheCachesAreTold(string name)
    {
        ManagementCall call = await Operations[name].Prepare(control);
        ControlCredentials key = await control.IssueKeyAsync(Guid.Parse(call.Path.Split('/')[^1]));
        Assert.Equal(HttpStatusCode.OK, await control.ReadOwnTenantAsync(key));

        HttpStatusCode meanwhile = default;
        control.DuringInvalidation.Enqueue(async () => meanwhile = await control.ReadOwnTenantAsync(key));

        using HttpResponseMessage response = await control.SendAsync(call, Ct);

        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, meanwhile);
    }

    [RequiresDockerFact]
    public async Task AQuarantine_IsRecordedInTheTrailOfTheTenantThatOwnsTheLink()
    {
        (Guid customer, long linkId) = await CustomerLinkAsync(control);

        using HttpResponseMessage response =
            await control.SendAsync(await Post(QuarantinePath(linkId), """{"reason": "Confirmed phishing."}"""), Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        string entry = Assert.Single(await Sql.StringsAsync(
            control.Database.DataSource,
            "SELECT action || '|' || subject_id || '|' || actor_type || '|' || (metadata->>'reason') FROM audit_log WHERE tenant_id = $1",
            [customer],
            Ct));
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"link.quarantined|{linkId}|api_key|Confirmed phishing."),
            entry);
    }

    /// <summary>
    /// Each call has the same API key, and its entry must name this key. Only the public form for abuse reports has no operator.
    /// An entry can be in the log of a different tenant. The archive of this tenant must not have the identifier of the key, so
    /// <c>ExportTenantData.WriteAuditEntry</c> knows each of these actions.
    /// </summary>
    [RequiresDockerTheory]
    [MemberData(nameof(Names))]
    public async Task AnEntry_NamesTheKeyThatMadeTheChange(string name)
    {
        Operation operation = Operations[name];

        using HttpResponseMessage response = await control.SendAsync(await operation.Prepare(control), Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(
            name switch
            {
                "a link is reported" => "different tenant: system",
                "a report is decided" or "a link is quarantined" or "a link is released" => "different tenant: api_key integration-tests",
                _ => "api_key integration-tests",
            },
            await Sql.ScalarAsync<string>(
                control.Database.DataSource,
                """
                SELECT CASE WHEN e.tenant_id <> $2 THEN 'different tenant: ' ELSE '' END || concat_ws(' ', e.actor_type, k.name)
                FROM audit_log e
                LEFT JOIN api_keys k ON k.id = e.actor_id AND k.tenant_id = $2
                WHERE e.action = $1
                ORDER BY e.occurred_at DESC, e.id DESC
                LIMIT 1
                """,
                [operation.Action, control.TenantId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task ABulkImport_RecordsEveryLinkAndTheBatch()
    {
        string first = control.Unique("bulk");
        string second = control.Unique("bulk");
        long batches = await control.EntriesAsync(AuditActions.LinkBulkImported);

        using HttpResponseMessage response = await ImportAsync(BulkRow(first), BulkRow("api"), BulkRow(second));
        string[] lines = (await response.Content.ReadAsStringAsync(Ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // "api" is a reserved slug, so the row in the middle is refused.
        Assert.Equal([true, false, true], lines.Select(IsCreated));
        Assert.Equal([first, second], await RecordedSlugsAsync(first, second));
        Assert.Equal(batches + 1, await control.EntriesAsync(AuditActions.LinkBulkImported));
    }

    /// <summary>The links are stored. An error now would break the answer off and leave the key of the caller in progress.</summary>
    [RequiresDockerFact]
    public async Task ABulkImport_IsCompleted_WhenACacheFails()
    {
        string slug = control.Unique("bulk");
        long batches = await control.EntriesAsync(AuditActions.LinkBulkImported);
        control.DuringInvalidation.Enqueue(NoAnswer);

        using HttpResponseMessage response = await ImportAsync(BulkRow(slug));
        string line = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(IsCreated(line), line);
        Assert.Empty(control.DuringInvalidation);
        Assert.Equal(batches + 1, await control.EntriesAsync(AuditActions.LinkBulkImported));
    }

    [RequiresDockerFact]
    public async Task ABulkRowWhoseEntryIsRefused_IsNotCreated_AndTheRowsBeforeItAreRecorded()
    {
        string first = control.Unique("bulk");
        string second = control.Unique("bulk");

        await using (await WriteFault.RefuseInsertsAsync(
            control.Database.DataSource,
            "audit_log",
            "NEW.metadata->>'slug' = '" + second + "'",
            Ct))
        {
            using HttpResponseMessage response = await ImportAsync(BulkRow(first), BulkRow(second));

            // The status is on the wire before the first row, so a failure can only break the stream.
            _ = await Assert.ThrowsAnyAsync<HttpRequestException>(() => response.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(
            [first],
            await Sql.StringsAsync(
                control.Database.DataSource,
                "SELECT slug::text FROM links WHERE slug::text = ANY($1)",
                [new[] { first, second }],
                Ct));
        Assert.Equal([first], await RecordedSlugsAsync(first, second));
    }

    private static string EntriesOf(string action) => "NEW.action = '" + action + "'";

    private static Task NoAnswer() => Task.FromException(new TimeoutException("Valkey does not answer."));

    private Task<WriteFault> RefuseEntriesAsync(string action) =>
        WriteFault.RefuseInsertsAsync(control.Database.DataSource, "audit_log", EntriesOf(action), Ct);

    private Task<bool> WaitingAsync() =>
        Sql.ScalarAsync<bool>(
            control.Database.DataSource,
            "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock')",
            cancellationToken: Ct);

    /// <summary>
    /// Makes a call on a link while another edit of it is under way: the call reads the link as it was, waits
    /// for the row, and finds it changed.
    /// </summary>
    private async Task<HttpResponseMessage> OvertakenByAnEditAsync(long linkId, ManagementCall call)
    {
        await using NpgsqlConnection editor = await control.Database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction edit = await editor.BeginTransactionAsync(Ct);

        await using (NpgsqlCommand command = new("UPDATE links SET title = 'overtaken', version = version + 1 WHERE id = $1", editor, edit))
        {
            _ = command.Parameters.Add(new NpgsqlParameter { Value = linkId });
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        Task<HttpResponseMessage> response = control.SendAsync(call, Ct);
        await UntilWaitingAsync("the call to wait for the row");
        await edit.CommitAsync(Ct);

        return await response;
    }

    // The call can also be the first one that its host answers at all, and on a busy machine that alone takes
    // longer than the default deadline.
    private Task UntilWaitingAsync(string because) => Eventually.TrueAsync(WaitingAsync, because, Ct, TimeSpan.FromMinutes(1));

    private Task<string?> LinkStateAsync(long linkId) =>
        Sql.ScalarAsync<string>(
            control.Database.DataSource,
            "SELECT version || '|' || coalesce(title, '') || '|' || (quarantined_at IS NOT NULL) FROM links WHERE id = $1",
            [linkId],
            Ct);

    private Task<IReadOnlyList<string>> ActionsAsync(Guid tenantId, long linkId) =>
        Sql.StringsAsync(
            control.Database.DataSource,
            "SELECT action FROM audit_log WHERE tenant_id = $1 AND subject_id = $2 ORDER BY occurred_at",
            [tenantId, linkId.ToString(CultureInfo.InvariantCulture)],
            Ct);

    /// <summary>Makes an operation on new rows and names the tables that grew or shrank.</summary>
    private async Task<IReadOnlyList<string>> RowsAddedByAsync(Operation operation)
    {
        ManagementCall call = await operation.Prepare(control);
        IReadOnlyList<string> before = await control.RowsAsync();

        using HttpResponseMessage response = await control.SendAsync(call, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));

        IReadOnlyList<string> after = await control.RowsAsync();
        List<string> changes = [];

        foreach ((string old, string now) in before.Zip(after))
        {
            string[] was = old.Split(": ");
            long added = long.Parse(now.Split(": ")[1], CultureInfo.InvariantCulture)
                - long.Parse(was[1], CultureInfo.InvariantCulture);

            if (added != 0)
            {
                changes.Add(string.Create(CultureInfo.InvariantCulture, $"{was[0]} {added:+0;-0}"));
            }
        }

        return changes;
    }

    private async Task<HttpResponseMessage> ImportAsync(params string[] rows)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/v1/links/bulk", UriKind.Relative));
        request.Headers.Add(KyberwareKeyAuthenticationOptions.ApiKeyHeader, control.Key.Token);
        request.Content = new StringContent(string.Join('\n', rows), Encoding.UTF8, "application/x-ndjson");

        return await control.SendAsync(request, Ct);
    }

    private string BulkRow(string slug) =>
        $$$"""{"link": {"domain_id": "{{{control.DomainId}}}", "slug": "{{{slug}}}", "target_url": "{{{Target}}}"}}""";

    private static bool IsCreated(string line)
    {
        using JsonDocument result = JsonDocument.Parse(line);

        return result.RootElement.GetProperty("ok").GetBoolean();
    }

    /// <summary>The slugs, of the given ones, that the trail records as created.</summary>
    private Task<IReadOnlyList<string>> RecordedSlugsAsync(params string[] slugs) =>
        Sql.StringsAsync(
            control.Database.DataSource,
            """
            SELECT e.metadata->>'slug'
            FROM audit_log e
            JOIN links l ON l.id::text = e.subject_id
            WHERE e.action = 'link.created' AND e.metadata->>'slug' = ANY($1)
            ORDER BY e.occurred_at
            """,
            [slugs],
            Ct);

    private static Task<ManagementCall> Post(string path, string? json = null) =>
        Task.FromResult(new ManagementCall(HttpMethod.Post, path, json));

    private static Task<ManagementCall> Patch(string path, object id, string json) =>
        Task.FromResult(new ManagementCall(HttpMethod.Patch, path + id, json));

    private static Task<ManagementCall> Delete(string path, object id) =>
        Task.FromResult(new ManagementCall(HttpMethod.Delete, path + id));

    private static string QuarantinePath(long linkId) =>
        string.Create(CultureInfo.InvariantCulture, $"/api/v1/admin/links/{linkId}/quarantine");

    private static Task<Guid> AppAsync(AuditedControlPlane c, Guid? domainId) =>
        TestSeed.AppAsync(c.Database, c.TenantId, domainId, "android", c.Unique("com.example"));

    private static async Task<(Guid Id, string Host)> DomainAsync(AuditedControlPlane c)
    {
        string host = TestSeed.UniqueHost("audited-domain");

        return (await TestSeed.DomainAsync(c.Database, c.TenantId, host), host);
    }

    private static async Task<Guid> UnprovenDomainAsync(AuditedControlPlane c)
    {
        (Guid id, string host) = await DomainAsync(c);
        c.PublishOwnership(c.TenantId, host);

        return id;
    }

    private static Task<long> LinkAsync(AuditedControlPlane c) =>
        TestSeed.LinkAsync(c.Database, c.TenantId, c.DomainId, c.Unique("link"), Target);

    private static async Task<(Guid TenantId, long LinkId)> CustomerLinkAsync(AuditedControlPlane c, bool quarantined = false)
    {
        (Guid customer, Guid domain) = await c.TenantWithDomainAsync();
        DateTimeOffset? since = quarantined ? DateTimeOffset.UtcNow : null;

        return (customer, await TestSeed.LinkAsync(c.Database, customer, domain, c.Unique("link"), Target, quarantinedAt: since));
    }

    private static Task<Guid> CampaignAsync(AuditedControlPlane c) =>
        c.InsertAsync("INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Winter') RETURNING id", c.TenantId);

    private static async Task<(Guid Id, Guid SubscriptionId)> DeadDeliveryAsync(AuditedControlPlane c)
    {
        Guid subscription = await c.SubscriptionAsync(c.TenantId);
        Guid delivery = await c.InsertAsync(
            """
            INSERT INTO webhook_deliveries (tenant_id, subscription_id, event_type, status, attempt)
            VALUES ($1, $2, 'link.created', 'dead', 8)
            RETURNING id
            """,
            c.TenantId,
            subscription);

        return (delivery, subscription);
    }

    /// <summary>One administrative operation.</summary>
    /// <param name="Action">The action its audit entry carries.</param>
    /// <param name="Prepare">Prepares the rows it changes and returns the call.</param>
    private sealed record Operation(string Action, Func<AuditedControlPlane, Task<ManagementCall>> Prepare);
}
