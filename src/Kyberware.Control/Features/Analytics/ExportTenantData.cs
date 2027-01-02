using System.Buffers;
using System.IO.Compression;
using System.Text.Json;

using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Campaigns;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Kyberware.Control.Features.Analytics;

/// <summary>
/// <c>GET /api/v1/exports/tenant</c> — everything the engine holds for one tenant, as one archive.
/// </summary>
/// <remarks>
/// <para>
/// This endpoint answers two requirements that are usually treated as chores and are in fact the
/// same product feature.
/// </para>
/// <list type="bullet">
///   <item>
///     <description>
///     <b>GDPR portability.</b> Article 20 gives a controller the right to receive their data in a
///     structured, commonly used, machine readable format. Newline delimited JSON in a ZIP is
///     precisely that, and it is readable by every tool a customer already has.
///     </description>
///   </item>
///   <item>
///     <description>
///     <b>DORA article 30 exit plan.</b> A financial institution using this engine has to be able
///     to demonstrate that it can leave. That is built as a product feature and a sales
///     argument rather than as a support process, and this is it: the exit plan is an HTTP request,
///     not a project.
///     </description>
///   </item>
/// </list>
/// <para>
/// <b>What is never exported.</b> No Argon2id hash of an API key, no SDK key hash, no webhook
/// shared secret, no login key hash, no signing key material. A portable copy of every credential a
/// tenant has ever held, sitting in a file that by definition leaves the building, would be a worse
/// outcome than an export with a documented gap — and the manifest documents the gap so nobody has
/// to guess whether it is a bug.
/// </para>
/// <para>
/// The archive is written straight to the response as it is read from the database. A tenant with
/// ten million attributions must not become ten million rows in memory, so every table is streamed
/// row by row (<see cref="RowByRowDbContextFactory"/>) with no tracking, and only some kilobytes of JSON are buffered.
/// </para>
/// <para>
/// Each file is the result of one query, so it has the rows of one instant. A database connection is thus in use until the
/// client has the file. A tenant can have one archive at a time, and a replica some of them (<see cref="AnalyticsGate"/>).
/// <see cref="ExportAnswer"/> ends an archive whose client is too slow, and one that takes longer than <see cref="MaxDuration"/>.
/// </para>
/// <para>
/// A member that the API has too has the same name and the same value here, also when the database has a different one. Thus
/// a client can send, for example, the routing rules of a link back without a change. Section 5 of <c>docs/api-stability.md</c>
/// has the differences.
/// </para>
/// </remarks>
public static class ExportTenantData
{
    /// <summary>Version of the export layout, published in the manifest.</summary>
    /// <remarks>
    /// <c>1.0</c> had the names of the database, for example <c>og_meta</c>, and texts that held JSON. All values of a campaign
    /// were in the member <c>utm</c>. The routing rules of a link had the names of .NET, for example <c>AppOrStore</c>, and the
    /// identifier of a link was a number.
    /// </remarks>
    public const string SchemaVersion = "2.0";

    /// <summary>The longest time for one archive.</summary>
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(30);

    /// <summary>How much JSON waits for the archive.</summary>
    private const int BufferSize = 32 * 1024;

    /// <summary>Producer string published in the manifest.</summary>
    private const string Producer = "Kyberware";

    /// <summary>
    /// Handles an export.
    /// </summary>
    /// <param name="context">The request, for the authenticated caller.</param>
    /// <param name="db">The control plane context.</param>
    /// <param name="contexts">Makes the context that reads the tables.</param>
    /// <param name="gate">Limits how many archives run at the same time.</param>
    /// <param name="credentials">Says if the credential of the request is still valid.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the archive, 429 when there are too many, or 404 when the tenant no longer exists.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static async Task<IResult> HandleAsync(
        HttpContext context,
        KyberwareDbContext db,
        RowByRowDbContextFactory contexts,
        AnalyticsGate gate,
        LiveCredential credentials,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(timeProvider);

        KyberwareCaller caller = context.RequireKyberwareCaller();
        IDisposable? place = await gate.EnterArchiveAsync(caller.TenantId, cancellationToken);

        if (place is null)
        {
            return AnalyticsGate.TooManyExports();
        }

        context.Response.RegisterForDispose(place);

        Tenant? tenant = await db.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == caller.TenantId, cancellationToken);

        if (tenant is null)
        {
            return KyberwareProblemResults.NotFound("The tenant does not exist.");
        }

        DateTimeOffset now = timeProvider.GetUtcNow();

        string fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"kyberware-export-{tenant.Slug}-{now:yyyyMMddHHmmss}.zip");

        return ExportAnswer.Create(
            context,
            place,
            MaxDuration,
            credentials,
            timeProvider,
            async (stream, check, token) =>
            {
                await using KyberwareDbContext rows = contexts.Create();
                await WriteArchiveAsync(stream, rows, tenant, now, check, token);
            },
            "application/zip",
            fileName);
    }

    /// <summary>Streams the whole archive into the response body.</summary>
    private static async Task WriteArchiveAsync(
        Stream destination,
        KyberwareDbContext db,
        Tenant tenant,
        DateTimeOffset now,
        Func<CancellationToken, Task> check,
        CancellationToken cancellationToken)
    {
        // Only the asynchronous members of the archive: Kestrel refuses a synchronous write to a response body.
        // leaveOpen: the response body is owned by the server, not by the archive.
        await using ZipArchive archive = await ZipArchive.CreateAsync(
            destination, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken);

        Dictionary<string, long> counts = new(StringComparer.Ordinal);

        counts["tenant.ndjson"] = await WriteEntryAsync(
            archive,
            "tenant.ndjson",
            OneAsync(tenant, cancellationToken),
            WriteTenant,
            check,
            cancellationToken);

        counts["domains.ndjson"] = await WriteEntryAsync(
            archive,
            "domains.ndjson",
            db.Domains.AsNoTracking().OrderBy(d => d.CreatedAt).AsAsyncEnumerable(),
            WriteDomain,
            check,
            cancellationToken);

        counts["apps.ndjson"] = await WriteEntryAsync(
            archive,
            "apps.ndjson",
            db.Apps
                .AsNoTracking()
                .OrderBy(a => a.CreatedAt)
                .Select(a => new PairedApp(
                    a,
                    db.Domains
                        .Where(d => db.AppDomains.Any(pairing => pairing.AppId == a.Id && pairing.DomainId == d.Id))
                        .Select(d => d.Id)
                        .ToList()))
                .AsAsyncEnumerable(),
            WriteApp,
            check,
            cancellationToken);

        counts["campaigns.ndjson"] = await WriteEntryAsync(
            archive,
            "campaigns.ndjson",
            db.Campaigns.AsNoTracking().OrderBy(c => c.CreatedAt).AsAsyncEnumerable(),
            WriteCampaign,
            check,
            cancellationToken);

        counts["links.ndjson"] = await WriteEntryAsync(
            archive,
            "links.ndjson",
            db.Links.AsNoTracking().OrderBy(l => l.Id).AsAsyncEnumerable(),
            WriteLink,
            check,
            cancellationToken);

        counts["webhooks.ndjson"] = await WriteEntryAsync(
            archive,
            "webhooks.ndjson",
            db.WebhookSubscriptions.AsNoTracking().OrderBy(w => w.CreatedAt).AsAsyncEnumerable(),
            WriteWebhook,
            check,
            cancellationToken);

        counts["api_keys.ndjson"] = await WriteEntryAsync(
            archive,
            "api_keys.ndjson",
            db.ApiKeys.AsNoTracking().OrderBy(k => k.CreatedAt).AsAsyncEnumerable(),
            WriteApiKey,
            check,
            cancellationToken);

        counts["installs.ndjson"] = await WriteEntryAsync(
            archive,
            "installs.ndjson",
            db.Installs.AsNoTracking().OrderBy(i => i.CreatedAt).AsAsyncEnumerable(),
            WriteInstall,
            check,
            cancellationToken);

        counts["attributions.ndjson"] = await WriteEntryAsync(
            archive,
            "attributions.ndjson",
            db.Attributions.AsNoTracking().OrderBy(a => a.MatchedAt).AsAsyncEnumerable(),
            WriteAttribution,
            check,
            cancellationToken);

        counts["abuse_reports.ndjson"] = await WriteEntryAsync(
            archive,
            "abuse_reports.ndjson",
            db.AbuseReports.AsNoTracking().OrderBy(r => r.CreatedAt).AsAsyncEnumerable(),
            WriteAbuseReport,
            check,
            cancellationToken);

        counts["audit_log.ndjson"] = await WriteEntryAsync(
            archive,
            "audit_log.ndjson",
            db.AuditLog.AsNoTracking().OrderBy(e => e.OccurredAt).AsAsyncEnumerable(),
            WriteAuditEntry,
            check,
            cancellationToken);

        await WriteManifestAsync(archive, tenant, now, counts, cancellationToken);
    }

    /// <summary>Writes the manifest entry.</summary>
    private static async Task WriteManifestAsync(
        ZipArchive archive,
        Tenant tenant,
        DateTimeOffset now,
        Dictionary<string, long> counts,
        CancellationToken cancellationToken)
    {
        TenantExportManifest manifest = new()
        {
            SchemaVersion = SchemaVersion,
            TenantId = tenant.Id,
            TenantSlug = tenant.Slug,
            GeneratedAt = now,
            Producer = Producer,
            Counts = counts,
            Omissions =
            [
                "api_keys.hash: the Argon2id hash of every control plane key is omitted. A key is "
                    + "replaced, never recovered.",
                "sdk_keys: omitted entirely, for the same reason. Re-issue them from the API.",
                "api_keys.revoked_at: the revoked keys are omitted. The API lists them at "
                    + "/api/v1/api-keys?include_revoked=true.",
                "webhook_subscriptions.secret_encrypted: the shared signing secret is omitted. "
                    + "Rotate the subscription to obtain a new one.",
                "webhook_deliveries: the deliveries are omitted. The API lists them at "
                    + "/api/v1/webhooks/deliveries.",
                "links.quarantined_at: the links in quarantine are omitted. The API lists them at "
                    + "/api/v1/links?include_quarantined=true.",
                "link_versions: the older versions of a link are omitted. The API lists them at "
                    + "/api/v1/links/{id}/versions.",
                "domain_verifications: the results of the domain checks are omitted. The API lists them at "
                    + "/api/v1/domains/{id}/verifications.",
                "installs.login_key_hash: only a release before 1.0.0-b1 stored this hash of a login key. It is "
                    + "omitted, because nothing uses it.",
                "audit_log.actor_id: null for a quarantine, its end, and a decision about an abuse report. It "
                    + "identifies a key or a person of the instance operator and is not part of a tenant's own data.",
                "click_events: the raw click stream is not in this archive. It is partitioned, and it is "
                    + "subject to the configured retention policy. The analytics export endpoint has only "
                    + "reports of it, in CSV or Parquet.",
                "sdk_events: the raw events of the SDKs are not in this archive, for the same reasons. The "
                    + "reports have the number and the value of the conversions.",
                "click_login_hints: the login hints are omitted, because they expire (after 24 hours by default).",
                "claim_codes: the claim codes are omitted, because they expire (after 60 minutes by default).",
                "signing_keys: engine key material, never a tenant's data.",
            ],
        };

        ZipArchiveEntry entry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);

        ArrayBufferWriter<byte> json = new();

        // The serializer flushes the writer synchronously, so the writer must not have the stream.
        await using (Utf8JsonWriter writer = new(json, new JsonWriterOptions { Indented = true }))
        {
            JsonSerializer.Serialize(writer, manifest, AnalyticsJsonContext.Default.TenantExportManifest);
        }

        await using Stream stream = await entry.OpenAsync(cancellationToken);
        await stream.WriteAsync(json.WrittenMemory, cancellationToken);
    }

    /// <summary>
    /// Streams one table into one newline delimited JSON entry.
    /// </summary>
    /// <typeparam name="T">The row type.</typeparam>
    /// <param name="archive">The archive being written.</param>
    /// <param name="name">Entry name.</param>
    /// <param name="rows">The rows, read lazily.</param>
    /// <param name="write">Writes one row's members.</param>
    /// <param name="check">Checks the credential before the first row.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many rows were written.</returns>
    /// <remarks>
    /// Newline delimited rather than one large JSON array, so a consumer can process the file with
    /// a streaming reader and a producer never has to know the row count in advance. Both matter at
    /// the size these files reach.
    /// </remarks>
    private static async Task<long> WriteEntryAsync<T>(
        ZipArchive archive,
        string name,
        IAsyncEnumerable<T> rows,
        Action<Utf8JsonWriter, T> write,
        Func<CancellationToken, Task> check,
        CancellationToken cancellationToken)
    {
        await check(cancellationToken);
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);

        await using Stream stream = await entry.OpenAsync(cancellationToken);
        ArrayBufferWriter<byte> lines = new(BufferSize);
        await using Utf8JsonWriter writer = new(lines, new JsonWriterOptions { Indented = false });

        long written = 0;

        await foreach (T row in rows.WithCancellation(cancellationToken))
        {
            write(writer, row);
            writer.Flush();

            // One JSON document per line. The writer is reset rather than recreated so the buffer
            // is reused across millions of rows.
            lines.Write("\n"u8);
            writer.Reset();
            written++;

            if (lines.WrittenCount >= BufferSize)
            {
                await WriteLinesAsync();
            }
        }

        await WriteLinesAsync();

        return written;

        async Task WriteLinesAsync()
        {
            await stream.WriteAsync(lines.WrittenMemory, cancellationToken);
            lines.ResetWrittenCount();
        }
    }

    /// <summary>Yields a single row as an asynchronous sequence.</summary>
    private static async IAsyncEnumerable<T> OneAsync<T>(
        T value,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        yield return value;

        await Task.CompletedTask;
    }

    private static void WriteTenant(Utf8JsonWriter writer, Tenant tenant)
    {
        writer.WriteStartObject();
        writer.WriteString("id", tenant.Id);
        writer.WriteString("slug", tenant.Slug);
        writer.WriteString("name", tenant.Name);
        writer.WriteString("status", tenant.Status);
        writer.WriteString("consent_mode", tenant.ConsentMode);
        WriteJson(writer, "settings", tenant.Settings);
        writer.WriteString("created_at", tenant.CreatedAt);
        writer.WriteEndObject();
    }

    private static void WriteDomain(Utf8JsonWriter writer, LinkDomain domain)
    {
        writer.WriteStartObject();
        writer.WriteString("id", domain.Id);
        writer.WriteString("host", domain.Host);
        writer.WriteBoolean("is_default", domain.IsDefault);
        writer.WriteString("tls_status", domain.TlsStatus);
        writer.WriteString("aasa_status", domain.AasaStatus);
        writer.WriteString("assetlinks_status", domain.AssetlinksStatus);
        WriteNullableInstant(writer, "last_verified_at", domain.LastVerifiedAt);
        WriteNullableInstant(writer, "ownership_verified_at", domain.OwnershipVerifiedAt);
        WriteJson(writer, "verification_log", domain.VerificationLog);
        WriteNullableString(writer, "consent_mode_override", domain.ConsentModeOverride);
        WriteJson(writer, "branding", domain.Branding);
        WriteJson(writer, "default_og", domain.DefaultOg);
        writer.WriteBoolean("is_active", domain.IsActive);
        writer.WriteString("created_at", domain.CreatedAt);
        writer.WriteEndObject();
    }

    /// <summary>An application and the domains that advertise it.</summary>
    private sealed record PairedApp(AppEntity App, List<Guid> DomainIds);

    private static void WriteApp(Utf8JsonWriter writer, PairedApp row)
    {
        AppEntity app = row.App;

        writer.WriteStartObject();
        writer.WriteString("id", app.Id);
        writer.WriteString("platform", app.Platform);
        writer.WriteString("bundle_id", app.BundleId);
        WriteNullableString(writer, "team_id", app.TeamId);
        WriteStringArray(writer, "cert_fingerprints", app.CertFingerprints);
        WriteStringArray(writer, "play_signing_fingerprints", app.PlaySigningFingerprints);
        WriteNullableString(writer, "store_id", app.StoreId);
        WriteNullableString(writer, "custom_scheme", app.CustomScheme);
        WriteNullableString(writer, "app_clip_bundle_id", app.AppClipBundleId);
        WriteNullableString(writer, "store_url", app.StoreUrl);
        WriteStringArray(writer, "domain_ids", row.DomainIds.Select(static id => id.ToString()));
        writer.WriteString("created_at", app.CreatedAt);
        writer.WriteEndObject();
    }

    private static void WriteCampaign(Utf8JsonWriter writer, Campaign campaign)
    {
        CampaignDocument values = CampaignStore.Parse(campaign.Utm);

        writer.WriteStartObject();
        writer.WriteString("id", campaign.Id);
        writer.WriteString("name", campaign.Name);
        WriteNullableString(writer, "target_url", values.TargetUrl);
        WriteNullableString(writer, "deeplink_path", values.DeeplinkPath);
        WriteJson(writer, "routing_rules", CampaignStore.RulesForExport(campaign.Utm));
        WriteJson(writer, "og", CampaignStore.Unreadable<OgMeta>(campaign.Utm, "og") ?? ControlJson.WriteOgMeta(values.Og));
        WriteJson(
            writer,
            "utm",
            CampaignStore.Unreadable<Dictionary<string, string>>(campaign.Utm, "utm") ?? ControlJson.WriteStringMap(values.Utm));
        WriteJson(
            writer,
            "tags",
            CampaignStore.Unreadable<string[]>(campaign.Utm, "tags") ?? JsonSerializer.Serialize(values.Tags, KyberwareJson.Default));
        writer.WriteString("created_at", campaign.CreatedAt);
        writer.WriteEndObject();
    }

    private static void WriteLink(Utf8JsonWriter writer, Link link)
    {
        writer.WriteStartObject();
        WriteLinkId(writer, "id", link.Id);
        writer.WriteString("domain_id", link.DomainId);
        writer.WriteString("slug", link.Slug);
        WriteNullableString(writer, "title", link.Title);
        WriteNullableString(writer, "description", link.Description);
        WriteNullableString(writer, "target_url", string.IsNullOrWhiteSpace(link.TargetUrl) ? null : link.TargetUrl);
        WriteNullableString(writer, "deeplink_path", link.DeeplinkPath);
        WriteJson(writer, "routing_rules", RulesOf(link));
        WriteJson(writer, "og", link.OgMeta);
        WriteJson(writer, "utm", ControlJson.CanReadUtm(link) ? ControlJson.WriteStringMap(ControlJson.ReadStringMap(link.Utm)) : link.Utm);
        WriteNullableGuid(writer, "campaign_id", link.CampaignId);
        WriteStringArray(writer, "tags", link.Tags);
        writer.WriteBoolean("is_active", link.IsActive);
        WriteNullableInstant(writer, "starts_at", link.StartsAt);
        WriteNullableInstant(writer, "expires_at", link.ExpiresAt);
        WriteNullableString(writer, "expired_url", link.ExpiredUrl);
        WriteNullableInstant(writer, "quarantined_at", link.QuarantinedAt);
        writer.WriteString("created_at", link.CreatedAt);
        writer.WriteString("updated_at", link.UpdatedAt);
        writer.WriteNumber("version", link.Version);
        writer.WriteEndObject();
    }

    private static void WriteWebhook(Utf8JsonWriter writer, WebhookSubscription subscription)
    {
        writer.WriteStartObject();
        writer.WriteString("id", subscription.Id);
        writer.WriteString("url", subscription.Url);
        WriteStringArray(writer, "event_types", subscription.EventTypes);
        writer.WriteBoolean("is_active", subscription.IsActive);
        writer.WriteString("created_at", subscription.CreatedAt);

        // secret_encrypted is deliberately absent; see the manifest's omissions.
        writer.WriteEndObject();
    }

    private static void WriteApiKey(Utf8JsonWriter writer, ApiKey key)
    {
        writer.WriteStartObject();
        writer.WriteString("id", key.Id);
        writer.WriteString("name", key.Name);
        writer.WriteString("prefix", key.Prefix);
        writer.WriteString("role", key.Role);
        WriteStringArray(writer, "scopes", key.Scopes);
        WriteNullableInstant(writer, "last_used_at", key.LastUsedAt);
        WriteNullableInstant(writer, "expires_at", key.ExpiresAt);
        WriteNullableInstant(writer, "revoked_at", key.RevokedAt);
        writer.WriteString("created_at", key.CreatedAt);

        // hash is deliberately absent; see the manifest's omissions.
        writer.WriteEndObject();
    }

    private static void WriteInstall(Utf8JsonWriter writer, Install install)
    {
        writer.WriteStartObject();
        writer.WriteString("id", install.Id);
        writer.WriteString("app_id", install.AppId);
        writer.WriteString("install_id", install.InstallId);
        writer.WriteString("first_open_at", install.FirstOpenAt);
        WriteNullableString(writer, "referrer", install.RawReferrer);
        writer.WriteString("platform", install.Platform);
        WriteNullableString(writer, "app_version", install.AppVersion);
        writer.WriteString("created_at", install.CreatedAt);
        writer.WriteEndObject();
    }

    private static void WriteAttribution(Utf8JsonWriter writer, AttributionRecord record)
    {
        writer.WriteStartObject();
        writer.WriteString("id", record.Id);

        // The "id" in installs.ndjson. "install_id" is the identifier that the SDK made, there and in the API.
        writer.WriteString("install_row_id", record.InstallId);
        WriteNullableString(writer, "click_id", record.ClickId);
        WriteLinkId(writer, "link_id", record.LinkId);
        writer.WriteString("match_type", record.MatchType);
        writer.WriteNumber("confidence", record.Confidence);
        writer.WriteString("matched_at", record.MatchedAt);

        if (record.WindowSeconds is { } window)
        {
            writer.WriteNumber("window_seconds", window);
        }
        else
        {
            writer.WriteNull("window_seconds");
        }

        WriteJson(writer, "evidence", record.Evidence);
        writer.WriteEndObject();
    }

    private static void WriteAbuseReport(Utf8JsonWriter writer, AbuseReport report)
    {
        writer.WriteStartObject();
        writer.WriteString("id", report.Id);
        WriteLinkId(writer, "link_id", report.LinkId);
        writer.WriteString("reason", report.Reason);
        WriteNullableString(writer, "details", report.Details);
        writer.WriteString("status", report.Status);
        writer.WriteBoolean("has_reporter_contact", report.ReporterEmailHash is { Length: > 0 });
        writer.WriteString("created_at", report.CreatedAt);
        WriteNullableInstant(writer, "resolved_at", report.ClosedAt());
        WriteNullableString(writer, "resolution_note", report.ResolutionNote);

        // reporter_email_hash is omitted: it identifies a reporter, who is not this tenant.
        writer.WriteEndObject();
    }

    private static void WriteAuditEntry(Utf8JsonWriter writer, AuditLogEntry entry)
    {
        // The instance operator makes these decisions, and the log is the one of the tenant that owns the link. See the manifest's
        // omissions.
        bool byOperator = entry.Action
            is LinkQuarantineService.QuarantineAction or LinkQuarantineService.ReleaseAction or TriageAbuseReport.AuditAction;

        writer.WriteStartObject();
        writer.WriteString("id", entry.Id);
        WriteNullableGuid(writer, "actor_id", byOperator ? null : entry.ActorId);
        writer.WriteString("actor_type", entry.ActorType);
        writer.WriteString("action", entry.Action);
        writer.WriteString("subject_type", entry.SubjectType);
        writer.WriteString("subject_id", entry.SubjectId);
        WriteJson(writer, "metadata", entry.Metadata);
        writer.WriteString("occurred_at", entry.OccurredAt);
        writer.WriteEndObject();
    }

    /// <summary>The routing rules of a link, with the names of the API.</summary>
    /// <remarks>
    /// Rules that nobody can read are in the archive as they are stored. Without them, a copy of the link would send each
    /// visitor to the target, and its owner would not know that there were rules.
    /// </remarks>
    private static string RulesOf(Link link) =>
        ControlJson.CanReadRoutingRules(link)
            ? JsonSerializer.Serialize(ControlJson.ReadRoutingRules(link.RoutingRules), KyberwareJson.Default)
            : link.RoutingRules;

    /// <summary>Writes the identifier of a link as the API does: as a text, because not each JSON reader can hold a number of 64 bits.</summary>
    private static void WriteLinkId(Utf8JsonWriter writer, string name, long? id) =>
        WriteNullableString(writer, name, id?.ToString(CultureInfo.InvariantCulture));

    /// <summary>Writes a JSON document as a value, and not as a text that a reader must read a second time.</summary>
    /// <remarks>PostgreSQL and the serializer give only complete documents, and none of them has a line break outside of a text.</remarks>
    private static void WriteJson(Utf8JsonWriter writer, string name, string document)
    {
        writer.WritePropertyName(name);
        writer.WriteRawValue(document, skipInputValidation: true);
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteNullableInstant(Utf8JsonWriter writer, string name, DateTimeOffset? value)
    {
        if (value is { } instant)
        {
            writer.WriteString(name, instant);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteNullableGuid(Utf8JsonWriter writer, string name, Guid? value)
    {
        if (value is { } identifier)
        {
            writer.WriteString(name, identifier);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteStringArray(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);

        foreach (string value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }
}
