using System.Text.Json;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Links;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;
using Kyberware.Persistence.Paging;
using Kyberware.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Kyberware.IntegrationTests.Persistence;

/// <summary>
/// Every control-plane repository writes a row and reads the same values back.
/// </summary>
/// <remarks>
/// The interesting half is the columns PostgreSQL types differently from C#: <c>jsonb</c> for the
/// routing rules and the evidence, <c>text[]</c> for tags and scopes, <c>numeric(3,2)</c> for a
/// confidence, <c>citext</c> for a slug, <c>bytea</c> for a hash. A provider that stored all of them
/// as strings would pass a round trip written against itself and fail against the schema — which is
/// why an in-memory provider is ruled out for this suite.
/// </remarks>
public sealed class RepositoryRoundTripTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task TenantRepository_CreatesAndReadsBack_IncludingTheConsentModeAndSettings()
    {
        await using ControlPlaneScope bootstrap = ControlPlaneScope.Open(Database);

        Tenant created = await bootstrap.Resolve<TenantRepository>().CreateAsync(
            new Tenant
            {
                Slug = "acme",
                Name = "ACME",
                Status = "active",
                ConsentMode = "full",
                Settings = """{"theme":"dark"}""",
            },
            Ct);

        Assert.NotEqual(Guid.Empty, created.Id);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, created.Id);
        TenantRepository tenants = scope.Resolve<TenantRepository>();

        Tenant? read = await tenants.GetAsync(created.Id, Ct);

        Assert.NotNull(read);
        Assert.Equal("acme", read.Slug);
        Assert.Equal("full", read.ConsentMode);
        Assert.Equal("""{"theme": "dark"}""", read.Settings);

        // citext again: the slug lookup has to ignore case here too.
        Assert.NotNull(await tenants.FindBySlugAsync("ACME", Ct));
    }

    [RequiresDockerFact]
    public async Task DomainRepository_RoundTripsADomainAndItsVerificationHistory()
    {
        string host = TestSeed.UniqueHost("domain-rt");
        Guid tenantId = await TestSeed.TenantAsync(Database, "domain-rt", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        DomainRepository domains = scope.Resolve<DomainRepository>();

        LinkDomain created = await domains.AddAsync(
            new LinkDomain
            {
                TenantId = tenantId,

                // Mixed case and a leading www., both of which HostNormalizer removes on the way in.
                Host = "WWW." + host.ToUpperInvariant(),
                IsDefault = true,
                ConsentModeOverride = "aggregate_only",
                Branding = """{"product_name":"Example"}""",
            },
            Ct);

        Assert.Equal(host, created.Host);

        LinkDomain? read = await domains.FindByHostAsync(host, Ct);

        Assert.NotNull(read);
        Assert.Equal(created.Id, read.Id);
        Assert.Equal("aggregate_only", read.ConsentModeOverride);

        _ = await domains.RecordVerificationAsync(
            new DomainVerification
            {
                DomainId = created.Id,
                Kind = "aasa",
                Status = "ok",
                HttpStatus = 200,
                RedirectCount = 0,
                Issues = "[]",
            },
            Ct);

        IReadOnlyList<DomainVerification> history = (await domains.GetVerificationHistoryAsync(created.Id, new PageRequest(10), Ct)).Items;

        Assert.Single(history);
        Assert.Equal("aasa", history[0].Kind);
        Assert.Equal(200, history[0].HttpStatus);

        DomainRuntimeConfig? runtime = await domains.GetRuntimeConfigAsync(host, Ct);

        Assert.NotNull(runtime);
        Assert.Equal(tenantId, runtime.TenantId);
        Assert.Equal(ConsentMode.AggregateOnly, runtime.DomainConsentMode);
    }

    [RequiresDockerFact]
    public async Task AppRepository_RoundTripsTheTextArrayColumnsAndTheDomainPairing()
    {
        string host = TestSeed.UniqueHost("app-rt");
        Guid tenantId = await TestSeed.TenantAsync(Database, "app-rt", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        AppRepository apps = scope.Resolve<AppRepository>();

        App created = await apps.AddAsync(
            new App
            {
                TenantId = tenantId,
                Platform = AppRepository.AndroidPlatform,
                BundleId = "sk.example.app",
                CertFingerprints = ["AA:BB", "CC:DD"],
                PlaySigningFingerprints = ["EE:FF"],
                StoreUrl = "https://play.google.com/store/apps/details?id=sk.example.app",
                CustomScheme = "example",
            },
            Ct);

        Assert.True(await apps.AttachDomainAsync(created.Id, domainId, Ct));

        App? read = await apps.GetAsync(created.Id, Ct);

        Assert.NotNull(read);
        Assert.Equal(["AA:BB", "CC:DD"], read.CertFingerprints);
        Assert.Equal(["EE:FF"], read.PlaySigningFingerprints);
        Assert.Equal("example", read.CustomScheme);

        IReadOnlyList<Kyberware.Domain.WellKnown.AndroidAppEntry> entries = await apps.GetAssetLinkEntriesAsync(domainId, Ct);

        Assert.Single(entries);
        Assert.Equal("sk.example.app", entries[0].PackageName);

        IReadOnlyList<App> forDomain = await apps.ListForDomainAsync(domainId, AppRepository.AndroidPlatform, Ct);
        Assert.Single(forDomain);

        // A domain that differs from this one only in a label that the normalization removes.
        Guid other = await TestSeed.TenantAsync(Database, "app-rt-other", cancellationToken: Ct);
        Guid otherDomain = await TestSeed.DomainAsync(Database, other, "www." + host, cancellationToken: Ct);
        await using ControlPlaneScope otherScope = ControlPlaneScope.Open(Database, other);
        AppRepository otherApps = otherScope.Resolve<AppRepository>();
        Assert.Empty(await otherApps.GetAssetLinkEntriesAsync(otherDomain, Ct));
        Assert.Empty(await otherApps.GetAssetLinkEntriesAsync(domainId, Ct));
    }

    [RequiresDockerFact]
    public async Task LinkRepository_RoundTripsALinkWithItsRevisionAndSnapshot()
    {
        string host = TestSeed.UniqueHost("link-rt");
        Guid tenantId = await TestSeed.TenantAsync(Database, "link-rt", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        LinkRepository links = scope.Resolve<LinkRepository>();

        long id = TestSeed.NextLinkId();

        Link created = await links.AddAsync(
            new Link
            {
                Id = id,
                TenantId = tenantId,
                DomainId = domainId,
                Slug = "SummerSale",
                Title = "Summer sale",
                TargetUrl = "https://example.test/summer",
                DeeplinkPath = "/promo/summer",
                RoutingRules = TestRules.IosAppOrStore("https://apps.apple.com/app/id1?pt=1&ct=summer"),
                OgMeta = JsonSerializer.Serialize(
                    new OgMeta { Title = "Summer", SiteName = "Example" },
                    KyberwareDomainJsonContext.Default.OgMeta),
                Utm = """{"utm_source":"print"}""",
                Tags = ["summer", "print"],
            },
            createdBy: null,
            Ct);

        // Normalised on the way in, which is what makes the printed URL case insensitive.
        Assert.Equal("summersale", created.Slug);
        Assert.Equal(1, created.Version);

        Link? read = await links.GetAsync(id, includeQuarantined: false, Ct);

        Assert.NotNull(read);
        Assert.Equal(["summer", "print"], read.Tags);
        Assert.Equal("/promo/summer", read.DeeplinkPath);

        read.Title = "Summer sale, extended";
        int version = await links.UpdateAsync(read, changedBy: null, "extended by a week", Ct);

        Assert.Equal(2, version);

        IReadOnlyList<LinkVersion> revisions = (await links.GetRevisionsAsync(id, new PageRequest(10), Ct)).Items;

        Assert.Equal(2, revisions.Count);
        Assert.Equal(2, revisions[0].Version);
        Assert.Equal("extended by a week", revisions[0].ChangeNote);

        LinkSnapshot? snapshot = await links.GetSnapshotAsync(id, Ct);

        Assert.NotNull(snapshot);
        Assert.Equal(id, snapshot.Id);
        Assert.Equal(ConsentMode.Full, snapshot.TenantConsentMode);
        Assert.Equal(2, snapshot.RoutingRules.Count);
        Assert.Equal(RoutingActionKind.AppOrStore, snapshot.RoutingRules[0].Then.Action);
        Assert.Equal("print", snapshot.Utm["utm_source"]);
    }

    [RequiresDockerFact]
    public async Task ApiKeyRepository_RoundTripsTheHashAndTheScopeArray()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "apikey-rt", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        ApiKeyRepository keys = scope.Resolve<ApiKeyRepository>();

        byte[] hash = [1, 2, 3, 4, 5];

        ApiKey created = await keys.AddAsync(
            new ApiKey
            {
                TenantId = tenantId,
                Name = "ci",
                Prefix = "abc12345",
                Hash = hash,
                Role = "editor",
                Scopes = ["links:read", "links:write"],
            },
            Ct);

        Assert.NotEqual(Guid.Empty, created.Id);

        ApiKey? read = await keys.FindByPrefixAsync("abc12345", Ct);

        Assert.NotNull(read);
        Assert.Equal(hash, read.Hash);
        Assert.Equal(["links:read", "links:write"], read.Scopes);
        Assert.Equal("editor", read.Role);
    }

    [RequiresDockerFact]
    public async Task AttributionRepository_RoundTripsTheInstallAndTheAttributionEvidence()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "attr-rt", cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId: null, "android", "sk.example.app", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        AttributionRepository attributions = scope.Resolve<AttributionRepository>();

        Install install = await attributions.GetOrCreateInstallAsync(
            new Install
            {
                TenantId = tenantId,
                AppId = appId,
                InstallId = "install-1",
                Platform = "android",
                AppVersion = "1.2.3",
            },
            Ct);

        // Idempotent by the unique index on (app_id, install_id): a second SDK call returns the row
        // that is already there rather than creating a second installation.
        Install again = await attributions.GetOrCreateInstallAsync(
            new Install
            {
                TenantId = tenantId,
                AppId = appId,
                InstallId = "install-1",
                Platform = "android",
            },
            Ct);

        Assert.Equal(install.Id, again.Id);

        AttributionWriteResult write = await attributions.TryCreateAsync(
            new AttributionRecord
            {
                TenantId = tenantId,
                InstallId = install.Id,
                ClickId = "click-1",
                LinkId = null,
                MatchType = "install_referrer",
                Confidence = 1.00m,
                WindowSeconds = 3600,
                Evidence = """{"strategy":"install_referrer"}""",
            },
            announce: null,
            Ct);

        Assert.Equal(AttributionOutcome.Created, write.Outcome);

        AttributionRecord? read = await attributions.FindByInstallAsync(install.Id, Ct);

        Assert.NotNull(read);
        Assert.Equal(1.00m, read.Confidence);
        Assert.Equal(3600, read.WindowSeconds);
        Assert.Equal("""{"strategy": "install_referrer"}""", read.Evidence);
    }

    [RequiresDockerFact]
    public async Task DomainRepository_AFailedRun_IsRecordedWithItsEvent()
    {
        (Guid tenantId, Guid domainId) = await SeedDomainAsync("domain-run");

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        WebhookSubscription subscription = await AddFailureSubscriptionAsync(scope, tenantId);

        Assert.True(await scope.Resolve<DomainRepository>().RecordVerificationRunAsync(
            domainId,
            await HostAsync(domainId),
            [FailedTlsCheck(domainId)],
            FailureEvent(),
            Ct));

        Assert.Equal(1L, await VerificationCountAsync(domainId));
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM webhook_deliveries WHERE subscription_id = $1 AND event_type = 'domain.verification_failed'",
                [subscription.Id],
                Ct));
    }

    [RequiresDockerFact]
    public async Task DomainRepository_AFailedRunWhoseOutboxRowIsRefused_RecordsNothing()
    {
        (Guid tenantId, Guid domainId) = await SeedDomainAsync("domain-run-atomic");

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        WebhookSubscription subscription = await AddFailureSubscriptionAsync(scope, tenantId);

        string host = await HostAsync(domainId);

        await using (await OutboxRefusal.BeginAsync(Database.DataSource, subscription.Id, Ct))
        {
            _ = await Assert.ThrowsAnyAsync<DbUpdateException>(
                () => scope.Resolve<DomainRepository>().RecordVerificationRunAsync(
                    domainId,
                    host,
                    [FailedTlsCheck(domainId)],
                    FailureEvent(),
                    Ct));
        }

        // The pass and the event that announces its failure commit together or not at all: a
        // recorded failure nobody was told about is the outcome the outbox exists to prevent.
        Assert.Equal(0L, await VerificationCountAsync(domainId));
        Assert.Null(
            await Sql.ScalarAsync<DateTime?>(
                Database.DataSource,
                "SELECT last_verified_at FROM domains WHERE id = $1",
                [domainId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task AbuseRepository_RecordsAReportAndQuarantinesTheLink()
    {
        string host = TestSeed.UniqueHost("abuse-rt");
        Guid tenantId = await TestSeed.TenantAsync(Database, "abuse-rt", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "bad", "https://example.test/", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        AbuseRepository abuse = scope.Resolve<AbuseRepository>();

        AbuseReport? report = await abuse.CreateReportAsync(Guid.CreateVersion7(), DateTimeOffset.UtcNow, linkId, "phishing", "looks like a bank", [9, 9, 9], Ct);

        Assert.NotNull(report);
        Assert.Equal("phishing", report.Reason);
        Assert.Equal([9, 9, 9], report.ReporterEmailHash);

        Assert.True(await abuse.QuarantineLinkAsync(linkId, Ct));

        // Quarantined, not deleted: the row has to stay so the edge can answer 410.
        Assert.NotNull(
            await Sql.ScalarAsync<DateTime?>(
                Database.DataSource,
                "SELECT quarantined_at FROM links WHERE id = $1",
                [linkId],
                Ct));

        IReadOnlyList<AbuseReport> queue = (await abuse.ListForTriageAsync(status: null, new PageRequest(50), Ct)).Items;
        Assert.Single(queue);
    }

    [RequiresDockerFact]
    public async Task WebhookRepository_RoundTripsASubscriptionAndEnqueuesADelivery()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "webhook-rt", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        WebhookRepository webhooks = scope.Resolve<WebhookRepository>();

        WebhookSubscription? subscription = await webhooks.AddSubscriptionAsync(
            new WebhookSubscription
            {
                TenantId = tenantId,
                Url = "https://hooks.example.test/kyberware",
                SecretEncrypted = [7, 7, 7],
                EventTypes = ["link.created", "attribution.created"],
            },
            maximumActive: 20,
            Ct);

        Assert.NotNull(subscription);
        Assert.NotEqual(Guid.Empty, subscription.Id);

        // A producer prepares the rows and saves them with its own change, in one transaction.
        List<WebhookDelivery> prepared = await WebhookRepository.PrepareDeliveriesAsync(
            scope.Db,
            tenantId,
            "link.created",
            """{"id":"1"}""",
            DateTimeOffset.UtcNow,
            Ct);
        scope.Db.WebhookDeliveries.AddRange(prepared);
        _ = await scope.Db.SaveChangesAsync(Ct);

        IReadOnlyList<WebhookDelivery> deliveries = (await webhooks.ListDeliveriesAsync(null, new PageRequest(10), Ct)).Items;

        Assert.Single(deliveries);
        Assert.Equal("link.created", deliveries[0].EventType);
        Assert.Equal(WebhookRepository.PendingStatus, deliveries[0].Status);

        IReadOnlyList<WebhookSubscription> read = (await webhooks.ListSubscriptionsAsync(includeDeleted: false, new PageRequest(50), Ct)).Items;

        Assert.Single(read);
        Assert.Equal(["link.created", "attribution.created"], read[0].EventTypes);
        Assert.Equal([7, 7, 7], read[0].SecretEncrypted);
    }

    [RequiresDockerFact]
    public async Task SlugSequenceAllocator_HandsOutStrictlyIncreasingValuesAcrossBlocks()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "slug-seq", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        SlugSequenceAllocator allocator = scope.Resolve<SlugSequenceAllocator>();

        List<long> values = [];

        for (int i = 0; i < 32; i++)
        {
            values.Add(await allocator.NextAsync(Ct));
        }

        Assert.Equal(values.Count, values.Distinct().Count());
        Assert.Equal(values.Order(), values);
    }

    [RequiresDockerFact]
    public async Task LinkRepository_RefusesAnUpdatePreparedFromAReadThatAQuarantineOvertook()
    {
        // The dangerous race: an operator's PATCH is prepared from a read, abuse enforcement
        // quarantines the link in between, and the PATCH - carrying quarantined_at = null from its
        // read - would silently reverse the takedown. The version is the concurrency token, so
        // the stale write is refused instead.
        string host = TestSeed.UniqueHost("link-race");
        Guid tenantId = await TestSeed.TenantAsync(Database, "link-race", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        long id = await TestSeed.LinkAsync(Database, tenantId, domainId, "contested", "https://example.test/contested", cancellationToken: Ct);

        await using ControlPlaneScope editor = ControlPlaneScope.Open(Database, tenantId);
        LinkRepository links = editor.Resolve<LinkRepository>();
        Link? stale = await links.GetAsync(id, includeQuarantined: false, Ct);
        Assert.NotNull(stale);

        await using (ControlPlaneScope enforcement = ControlPlaneScope.Open(Database, tenantId))
        {
            Assert.True(await enforcement.Resolve<AbuseRepository>().QuarantineLinkAsync(id, Ct));
        }

        stale.Title = "edited from a read that predates the quarantine";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => links.UpdateAsync(stale, changedBy: null, "stale edit", Ct));

        await using ControlPlaneScope reader = ControlPlaneScope.Open(Database, tenantId);
        Link? current = await reader.Resolve<LinkRepository>().GetAsync(id, includeQuarantined: true, Ct);
        Assert.NotNull(current);
        Assert.NotNull(current.QuarantinedAt);
        Assert.Null(current.Title);
    }

    [RequiresDockerFact]
    public async Task AbuseRepository_QuarantineAndReleaseAreVersionedAndInTheHistory()
    {
        string host = TestSeed.UniqueHost("link-quarantine");
        Guid tenantId = await TestSeed.TenantAsync(Database, "link-quarantine", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        long id = await TestSeed.LinkAsync(Database, tenantId, domainId, "withdrawn", "https://example.test/withdrawn", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        AbuseRepository abuse = scope.Resolve<AbuseRepository>();

        Assert.True(await abuse.QuarantineLinkAsync(id, Ct));
        Assert.False(await abuse.QuarantineLinkAsync(id, Ct));
        Assert.True(await abuse.ReleaseLinkAsync(id, Ct));

        await using ControlPlaneScope reader = ControlPlaneScope.Open(Database, tenantId);
        LinkRepository links = reader.Resolve<LinkRepository>();
        Link? link = await links.GetAsync(id, includeQuarantined: false, Ct);
        Assert.NotNull(link);
        Assert.Null(link.QuarantinedAt);

        // One version per state change, each with its own revision row, so the history says
        // when the link was withdrawn and when it came back.
        IReadOnlyList<LinkVersion> revisions = (await links.GetRevisionsAsync(id, new PageRequest(10), Ct)).Items;
        Assert.Equal(link.Version, revisions[0].Version);
        Assert.Contains(revisions, r => r.ChangeNote == "Quarantined by abuse enforcement.");
        Assert.Contains(revisions, r => r.ChangeNote == "Released from quarantine after review.");
    }

    [RequiresDockerFact]
    public async Task LinkRepository_AddAsync_StoresAnInactiveLinkAsInactive()
    {
        // is_active has a store default of true. Without a sentinel EF Core treats the CLR default
        // (false) as "not provided", omits the column, and the database makes the link active.
        string host = TestSeed.UniqueHost("link-inactive");
        Guid tenantId = await TestSeed.TenantAsync(Database, "link-inactive", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        LinkRepository links = scope.Resolve<LinkRepository>();
        long id = TestSeed.NextLinkId();

        await links.AddAsync(
            new Link
            {
                Id = id,
                TenantId = tenantId,
                DomainId = domainId,
                Slug = "draft",
                TargetUrl = "https://example.test/draft",
                RoutingRules = TestRules.WebDefault(),
                IsActive = false,
            },
            createdBy: null,
            Ct);

        Assert.False(
            await Sql.ScalarAsync<bool>(Database.DataSource, "SELECT is_active FROM links WHERE id = $1", [id], Ct),
            "a link created as inactive was stored as active");
    }

    [RequiresDockerFact]
    public async Task IdempotencyStore_ReplaysAStoredResponseForTheSameKey()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "idem-rt", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        IdempotencyStore store = scope.Resolve<IdempotencyStore>();

        byte[] requestHash = [1, 1, 2, 3, 5];

        IdempotencyLookup first = await store.BeginAsync("key-1", "POST /api/v1/links", requestHash, Ct);

        Assert.Equal(IdempotencyOutcome.Proceed, first.Outcome);

        Assert.Equal(1, await store.CompleteAsync("key-1", "POST /api/v1/links", 201, """{"id":"1"}""", Ct));

        IdempotencyLookup replay = await store.BeginAsync("key-1", "POST /api/v1/links", requestHash, Ct);

        Assert.Equal(IdempotencyOutcome.Replay, replay.Outcome);
        Assert.Equal(201, replay.ResponseStatus);
        Assert.Equal("""{"id":"1"}""", replay.ResponseBody);
    }

    [RequiresDockerFact]
    public async Task IdempotencyStore_AnExpiredKeyNotYetPruned_IsReservedAfreshForExactlyOneRequest()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "idem-expired", cancellationToken: Ct);

        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId);
        IdempotencyStore store = scope.Resolve<IdempotencyStore>();

        byte[] firstHash = [1, 2, 3];
        byte[] secondHash = [4, 5, 6];

        Assert.Equal(IdempotencyOutcome.Proceed, (await store.BeginAsync("key-x", "POST /api/v1/links", firstHash, Ct)).Outcome);
        Assert.Equal(1, await store.CompleteAsync("key-x", "POST /api/v1/links", 201, """{"id":"old"}""", Ct));

        // The retention window passes; the pruning job has not run yet.
        await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE idempotency_records SET expires_at = now() - interval '1 minute' WHERE tenant_id = $1 AND key = 'key-x'",
            [tenantId],
            Ct);

        // The key is new again: the first request takes the row over as a fresh reservation…
        Assert.Equal(IdempotencyOutcome.Proceed, (await store.BeginAsync("key-x", "POST /api/v1/links", secondHash, Ct)).Outcome);

        // …so a concurrent retry of it waits instead of running a second time, and nothing of the
        // expired response can be replayed.
        IdempotencyLookup retry = await store.BeginAsync("key-x", "POST /api/v1/links", secondHash, Ct);
        Assert.Equal(IdempotencyOutcome.InProgress, retry.Outcome);

        Assert.Equal(1, await store.CompleteAsync("key-x", "POST /api/v1/links", 201, """{"id":"new"}""", Ct));
        IdempotencyLookup replay = await store.BeginAsync("key-x", "POST /api/v1/links", secondHash, Ct);
        Assert.Equal(IdempotencyOutcome.Replay, replay.Outcome);
        Assert.Equal("""{"id":"new"}""", replay.ResponseBody);

        // And the new response is kept for a whole window, not for what was left of the old one.
        Assert.True(
            await Sql.ScalarAsync<bool>(
                Database.DataSource,
                "SELECT expires_at > now() + interval '1 hour' FROM idempotency_records WHERE tenant_id = $1 AND key = 'key-x'",
                [tenantId],
                Ct));
    }

    private static DomainVerification FailedTlsCheck(Guid domainId) => new()
    {
        DomainId = domainId,
        Kind = "tls",
        Status = "failed",
        HttpStatus = null,
        RedirectCount = 0,
        Issues = "[]",
    };

    private static OutboxEvent FailureEvent() =>
        new("domain.verification_failed", """{"event": "domain.verification_failed"}""");

    private static async Task<WebhookSubscription> AddFailureSubscriptionAsync(ControlPlaneScope scope, Guid tenantId) =>
        Assert.IsType<WebhookSubscription>(await scope.Resolve<WebhookRepository>().AddSubscriptionAsync(
            new WebhookSubscription
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Url = "https://example.com/hooks/domains",
                SecretEncrypted = [1, 2, 3],
                EventTypes = ["domain.verification_failed"],
                IsActive = true,
                CreatedAt = DateTimeOffset.UtcNow,
            },
            maximumActive: 20,
            Ct));

    private async Task<(Guid TenantId, Guid DomainId)> SeedDomainAsync(string name)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost(name), cancellationToken: Ct);
        return (tenantId, domainId);
    }

    private async Task<string> HostAsync(Guid domainId) =>
        (await Sql.ScalarAsync<string>(Database.DataSource, "SELECT host::text FROM domains WHERE id = $1", [domainId], Ct))!;

    private Task<long> VerificationCountAsync(Guid domainId) =>
        Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM domain_verifications WHERE domain_id = $1",
            [domainId],
            Ct);
}
