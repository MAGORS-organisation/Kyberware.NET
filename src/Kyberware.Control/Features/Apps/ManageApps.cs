using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kyberware.Control.Features.Apps;

/// <summary>
/// <c>GET</c>, <c>POST</c>, <c>PATCH</c> and <c>DELETE /api/v1/apps</c>.
/// </summary>
/// <remarks>
/// Neither the platform nor the bundle identifier can be edited. Both are part of the identity an
/// association file publishes, and changing one in place would leave every device that has already
/// cached the file pointing at an application that no longer claims the host.
/// </remarks>
public static class ManageApps
{
    /// <summary>Stored platform value for an iOS application.</summary>
    private const string IosPlatform = "ios";

    /// <summary>Stored platform value for an Android application.</summary>
    private const string AndroidPlatform = "android";

    private const string UniqueViolation = "23505";

    /// <summary>Lists the tenant's applications.</summary>
    /// <param name="page">Which page.</param>
    /// <param name="apps">Application storage.</param>
    /// <param name="pairings">Reads which domains each application is paired with.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The applications.</returns>
    public static async Task<IResult> ListAsync(
        [AsParameters] PageQuery page,
        AppRepository apps,
        AppDomainPairings pairings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(pairings);

        PagedResponse<AppEntity> rows = await apps.ListAsync(page.Request, cancellationToken);
        ILookup<Guid, Guid> domains =
            await pairings.ForAppsAsync([.. rows.Items.Select(row => row.Id)], cancellationToken);

        return TypedResults.Ok(rows.Map(row => Project(row, [.. domains[row.Id]], PlaySigningWarnings(row))));
    }

    /// <summary>Reads one application.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="apps">Application storage.</param>
    /// <param name="pairings">Reads which domains the application is paired with.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the application, or 404.</returns>
    public static async Task<IResult> GetAsync(
        Guid id,
        AppRepository apps,
        AppDomainPairings pairings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(pairings);

        AppEntity? app = await apps.GetAsync(id, cancellationToken);

        if (app is null)
        {
            return KyberwareProblem.NotFound("There is no application with that identifier.");
        }

        IReadOnlyList<Guid> domains = await pairings.ForAppAsync(id, cancellationToken);

        return TypedResults.Ok(Project(app, domains, PlaySigningWarnings(app)));
    }

    /// <summary>Registers an application.</summary>
    /// <param name="request">The application to register.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="apps">Application storage.</param>
    /// <param name="pairings">Checks and writes the domain pairings.</param>
    /// <param name="safety">The target URL safety pipeline, for the store URL.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached association files of the paired hosts.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>201 with the application and any warnings, or a problem document.</returns>
    /// <remarks>
    /// An Android registration whose fingerprints do not look like Play App Signing fingerprints is
    /// accepted with a warning rather than refused. It is legitimate — a build installed straight
    /// from a developer machine is signed with the upload certificate — but it is also the single
    /// most common reason app links work in development and silently stop working in production, and
    /// the operator has to be told at the moment they can still act on it.
    /// </remarks>
    public static async Task<IResult> CreateAsync(
        CreateAppRequest request,
        HttpContext http,
        AppRepository apps,
        AppDomainPairings pairings,
        IUrlSafetyChecker safety,
        AuditLogWriter audit,
        EdgeCaches cache,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(pairings);
        ArgumentNullException.ThrowIfNull(safety);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);
        string platform = request.Platform?.Trim().ToLowerInvariant() ?? string.Empty;

        if (platform is not (IosPlatform or AndroidPlatform))
        {
            errors["platform"] = ["The platform must be ios or android."];
        }

        if (string.IsNullOrWhiteSpace(request.BundleId))
        {
            errors["bundle_id"] = ["A bundle identifier or package name is required."];
        }
        else if (platform == IosPlatform && !AppIdentifiers.IsIosBundleId(request.BundleId.Trim()))
        {
            errors["bundle_id"] = [AppIdentifiers.IosBundleIdRule];
        }
        else if (platform == AndroidPlatform && !AppIdentifiers.IsAndroidPackageName(request.BundleId.Trim()))
        {
            errors["bundle_id"] = [AppIdentifiers.AndroidPackageNameRule];
        }

        if (platform == IosPlatform && string.IsNullOrWhiteSpace(request.TeamId))
        {
            errors["team_id"] =
            [
                "iOS needs the Apple team identifier: the association file publishes "
                + "<team>.<bundle>, and an entry without the team prefix makes iOS reject the whole "
                + "file rather than just that entry.",
            ];
        }

        ValidateAppleIdentifiers(request.TeamId, request.AppClipBundleId, errors);

        List<string> fingerprints = NormalizeFingerprints("cert_fingerprints", request.CertFingerprints, errors);
        List<string> playSigningFingerprints =
            NormalizeFingerprints("play_signing_fingerprints", request.PlaySigningFingerprints ?? [], errors);

        TextLimit.Check(Trim(request.StoreId), AppIdentifiers.MaxLength, "store_id", errors);
        TextLimit.Check(Trim(request.CustomScheme), AppIdentifiers.MaxLength, "custom_scheme", errors);
        await pairings.ValidateAsync(request.DomainIds, errors, cancellationToken);

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors, "The application cannot be registered as described.");
        }

        if (await RefuseUnsafeStoreUrlAsync(Trim(request.StoreUrl), safety, cancellationToken) is { } refused)
        {
            return refused;
        }

        AppEntity app = new()
        {
            TenantId = caller.TenantId,
            Platform = platform,
            BundleId = request.BundleId.Trim(),
            TeamId = Trim(request.TeamId)?.ToUpperInvariant(),
            CertFingerprints = fingerprints,
            PlaySigningFingerprints = playSigningFingerprints,
            StoreId = Trim(request.StoreId),
            StoreUrl = Trim(request.StoreUrl),
            CustomScheme = Trim(request.CustomScheme)?.ToLowerInvariant(),
            AppClipBundleId = Trim(request.AppClipBundleId),
        };

        IReadOnlyList<Guid> attached;

        try
        {
            attached = await audit.RecordAsync(
                async token =>
                {
                    await apps.AddAsync(app, token);
                    return await pairings.ReplaceAsync(app.Id, request.DomainIds, token);
                },
                _ => Describe(caller, AuditActions.AppCreated, app),
                cancellationToken);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: UniqueViolation })
        {
            // One registration per platform and bundle identifier in a tenant (uq_apps_tenant_platform_bundle).
            // The unique index is the arbiter; the caller is told to update the existing one.
            return KyberwareProblem.Conflict(
                ProblemCodes.AppTaken,
                "The application is already registered.",
                "An application with this platform and bundle identifier already exists in this "
                + "tenant. Update that registration instead of adding a second one.");
        }
        catch (DomainFullException full)
        {
            return TooManyApps(full);
        }

        await InvalidatePairedHostsAsync(pairings, cache, attached);

        return TypedResults.Created(
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/apps/{app.Id}"),
            Project(app, attached, PlaySigningWarnings(app)));
    }

    /// <summary>Changes an application.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="request">The fields to change.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="apps">Application storage.</param>
    /// <param name="pairings">Checks and writes the domain pairings.</param>
    /// <param name="safety">The target URL safety pipeline, for the store URL.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached association files of the paired hosts.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the application, or a problem document.</returns>
    public static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateAppRequest request,
        HttpContext http,
        AppRepository apps,
        AppDomainPairings pairings,
        IUrlSafetyChecker safety,
        AuditLogWriter audit,
        EdgeCaches cache,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(pairings);
        ArgumentNullException.ThrowIfNull(safety);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        AppEntity? app = await apps.GetAsync(id, cancellationToken);

        if (app is null)
        {
            return KyberwareProblem.NotFound("There is no application with that identifier.");
        }

        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);
        List<string> fingerprints = NormalizeFingerprints("cert_fingerprints", request.CertFingerprints.Value ?? [], errors);
        List<string> playSigningFingerprints =
            NormalizeFingerprints("play_signing_fingerprints", request.PlaySigningFingerprints.Value ?? [], errors);

        if (request.TeamId.IsGiven
            && string.IsNullOrWhiteSpace(request.TeamId.Value)
            && string.Equals(app.Platform, IosPlatform, StringComparison.OrdinalIgnoreCase))
        {
            // The same rule as on creation. An iOS app without a team identifier is left out of the
            // association file, so clearing it would silently switch universal links off.
            errors["team_id"] =
            [
                "An iOS application needs its Apple team identifier; it cannot be cleared.",
            ];
        }

        ValidateAppleIdentifiers(request.TeamId.Value, request.AppClipBundleId.Value, errors);

        TextLimit.Check(Trim(request.StoreId.Value), AppIdentifiers.MaxLength, "store_id", errors);
        TextLimit.Check(Trim(request.CustomScheme.Value), AppIdentifiers.MaxLength, "custom_scheme", errors);
        await pairings.ValidateAsync(request.DomainIds.Value ?? [], errors, cancellationToken);

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors, "The application cannot be changed as described.");
        }

        // A client can send the application back as it read it. A URL that does not change is not checked again, and it is not
        // written: the re-check of the URLs can have removed it since the read.
        string? storeUrl = Trim(request.StoreUrl.Or(app.StoreUrl));
        bool storeUrlChanges = !string.Equals(storeUrl, app.StoreUrl, StringComparison.Ordinal);

        if (storeUrlChanges
            && await RefuseUnsafeStoreUrlAsync(storeUrl, safety, cancellationToken) is { } refused)
        {
            return refused;
        }

        IReadOnlyList<Guid> previouslyAttached = [];
        IReadOnlyList<Guid> attached = [];

        try
        {
            app = await audit.RecordAsync(
                async token =>
                {
                    AppEntity? changed = await apps.ChangeAsync(id, Apply, token);

                    // Read before the replacement: a host the application is being detached from has to
                    // drop its cached association file too, or it keeps advertising the app until the
                    // entry expires.
                    previouslyAttached = await pairings.ForAppAsync(id, token);
                    attached = changed is not null && request.DomainIds.IsGiven
                        ? await pairings.ReplaceAsync(id, request.DomainIds.Value ?? [], token)
                        : previouslyAttached;

                    return changed;
                },
                changed => changed is null
                    ? null
                    : Describe(caller, AuditActions.AppUpdated, changed, new() { ["fields"] = AdministrativeAudit.Fields(request) }),
                cancellationToken);
        }
        catch (DomainFullException full)
        {
            return TooManyApps(full);
        }

        if (app is null)
        {
            return KyberwareProblem.NotFound("There is no application with that identifier.");
        }

        await InvalidatePairedHostsAsync(pairings, cache, [.. attached.Union(previouslyAttached)]);

        return TypedResults.Ok(Project(app, attached, PlaySigningWarnings(app)));

        void Apply(AppEntity stored)
        {
            stored.TeamId = request.TeamId.IsGiven ? Trim(request.TeamId.Value)?.ToUpperInvariant() : stored.TeamId;
            stored.CertFingerprints = request.CertFingerprints.IsGiven ? fingerprints : stored.CertFingerprints;
            stored.PlaySigningFingerprints =
                request.PlaySigningFingerprints.IsGiven ? playSigningFingerprints : stored.PlaySigningFingerprints;
            stored.StoreId = Trim(request.StoreId.Or(stored.StoreId));
            stored.StoreUrl = storeUrlChanges ? storeUrl : stored.StoreUrl;
            stored.CustomScheme = Trim(request.CustomScheme.Or(stored.CustomScheme))?.ToLowerInvariant();
            stored.AppClipBundleId = Trim(request.AppClipBundleId.Or(stored.AppClipBundleId));
        }
    }

    /// <summary>Removes an application.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="apps">Application storage.</param>
    /// <param name="pairings">Reads the domains that will stop advertising it.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached association files of the paired hosts.</param>
    /// <param name="credentialCache">Drops cached SDK key verifications for the removed application.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204, or 404.</returns>
    public static async Task<IResult> DeleteAsync(
        Guid id,
        HttpContext http,
        AppRepository apps,
        AppDomainPairings pairings,
        AuditLogWriter audit,
        EdgeCaches cache,
        KyberwareCredentialCache credentialCache,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(pairings);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(credentialCache);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        IReadOnlyList<Guid> attached = await pairings.ForAppAsync(id, cancellationToken);

        bool removed = await audit.RecordAsync(
            token => apps.RemoveAsync(id, token),
            done => done
                ? AdministrativeAudit.Entry(caller, AuditActions.AppDeleted, AuditActions.AppSubject, id.ToString())
                : null,
            cancellationToken);

        if (!removed)
        {
            return KyberwareProblem.NotFound("There is no application with that identifier.");
        }

        await credentialCache.InvalidateAppAsync(id);

        await InvalidatePairedHostsAsync(pairings, cache, attached);

        return TypedResults.NoContent();
    }

    /// <summary>The answer to a request that would give a domain too many applications.</summary>
    /// <param name="full">What the store said. It names the host and the number.</param>
    /// <returns>409. Nothing of the request is stored.</returns>
    private static IResult TooManyApps(DomainFullException full) =>
        KyberwareProblem.Conflict(
            ProblemCodes.QuotaExceeded,
            "The domain has too many applications.",
            full.Message + " Remove the domain from other applications, or use a different domain.");

    /// <summary>Describes a write of an application for the audit trail.</summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <param name="action">What was done, from <see cref="AuditActions"/>.</param>
    /// <param name="app">The stored row.</param>
    /// <param name="details">What else the entry has.</param>
    /// <returns>The entry.</returns>
    private static AuditLogEntry Describe(
        KyberwareCaller caller,
        string action,
        AppEntity app,
        Dictionary<string, string>? details = null) =>
        AdministrativeAudit.Entry(
            caller,
            action,
            AuditActions.AppSubject,
            app.Id.ToString(),
            new Dictionary<string, string>(details ?? [], StringComparer.Ordinal)
            {
                ["platform"] = app.Platform,
                ["bundle_id"] = app.BundleId,
            });

    /// <summary>Projects a stored application.</summary>
    /// <param name="app">The stored row.</param>
    /// <param name="domainIds">Domains the application is paired with.</param>
    /// <param name="warnings">Warnings that do not block registration.</param>
    /// <returns>The representation.</returns>
    private static AppResponse Project(
        AppEntity app,
        IReadOnlyList<Guid> domainIds,
        IReadOnlyList<string> warnings) => new()
        {
            Id = app.Id,
            TenantId = app.TenantId,
            Platform = app.Platform,
            BundleId = app.BundleId,
            TeamId = app.TeamId,
            CertFingerprints = app.CertFingerprints,
            PlaySigningFingerprints = app.PlaySigningFingerprints,
            StoreId = app.StoreId,
            StoreUrl = app.StoreUrl,
            CustomScheme = app.CustomScheme,
            AppClipBundleId = app.AppClipBundleId,
            DomainIds = domainIds,
            Warnings = warnings,
            CreatedAt = app.CreatedAt,
        };

    /// <summary>
    /// Produces the Play App Signing warning when a fingerprint does not look Play-signed.
    /// </summary>
    /// <param name="app">The application.</param>
    /// <returns>The warnings, empty when there is nothing to say.</returns>
    /// <remarks>
    /// The heuristic lives in <see cref="WellKnownValidator.LooksLikeUploadCertificate"/> so that the
    /// registration endpoint and the nightly association file validator reach the same verdict. An
    /// operator silences the warning by stating which fingerprints came from Play App Signing, which
    /// is the only way the engine can tell the two apart: both are ordinary SHA-256 digests.
    /// </remarks>
    private static List<string> PlaySigningWarnings(AppEntity app)
    {
        if (!string.Equals(app.Platform, AndroidPlatform, StringComparison.Ordinal))
        {
            return [];
        }

        if (app.CertFingerprints.Count == 0 && app.PlaySigningFingerprints.Count == 0)
        {
            return
            [
                "No signing certificate fingerprint is registered, so the Digital Asset Links file "
                + "for this application cannot be generated and Android app links will not verify.",
            ];
        }

        List<string> warnings = [];

        foreach (string fingerprint in app.CertFingerprints)
        {
            if (WellKnownValidator.LooksLikeUploadCertificate(fingerprint, app.PlaySigningFingerprints))
            {
                warnings.Add(
                    "The registered fingerprint does not match any fingerprint you have declared as "
                    + "coming from Play App Signing. If this is the upload certificate from your "
                    + "local keystore, app links will verify in a debug build and silently fail for "
                    + "every install from the Play Store. Copy the SHA-256 from Play Console under "
                    + "Protected with Play, Play app signing, App signing key, and record it as a "
                    + "Play signing fingerprint.");

                break;
            }
        }

        return warnings;
    }

    /// <summary>
    /// Drops the cached association files of every host that advertises an application.
    /// </summary>
    /// <param name="pairings">Pairing storage, used to turn identifiers into hosts.</param>
    /// <param name="cache">Drops the cached association files of the hosts.</param>
    /// <param name="domainIds">The domains involved.</param>
    /// <returns>A task that completes when the edge nodes have been told, or when that has failed.</returns>
    /// <remarks>
    /// Registering an application changes what <c>/.well-known/assetlinks.json</c> and the Apple
    /// association file contain for its hosts, and those documents are cached at the edge. Without
    /// this the change would not be visible until the entry expired.
    /// </remarks>
    private static async Task InvalidatePairedHostsAsync(
        AppDomainPairings pairings,
        EdgeCaches cache,
        IReadOnlyList<Guid> domainIds)
    {
        if (domainIds.Count == 0)
        {
            return;
        }

        // The change is stored by now, so a caller that hangs up must not stop this.
        IReadOnlyList<string> hosts = await pairings.HostsAsync(domainIds, CancellationToken.None);

        foreach (string host in hosts)
        {
            await cache.DropHostAsync(host);
        }
    }

    /// <summary>
    /// Normalizes SHA-256 certificate fingerprints to the colon separated uppercase hex form.
    /// </summary>
    /// <param name="member">The name of the list, for an error.</param>
    /// <param name="fingerprints">The values supplied.</param>
    /// <param name="errors">Field errors collected so far.</param>
    /// <returns>The normalized fingerprints.</returns>
    /// <remarks>
    /// <para>
    /// Google prints the fingerprint with colons and Java prints it without, and an operator will
    /// paste whichever they have in front of them. Both forms are accepted and stored in one shape,
    /// so a comparison against the published association file never fails on punctuation.
    /// </para>
    /// <para>
    /// An empty place is an error too. If it were left out, a change with only an empty place would
    /// remove each fingerprint, and the association file of the application with them.
    /// </para>
    /// </remarks>
    private static List<string> NormalizeFingerprints(
        string member,
        IReadOnlyList<string> fingerprints,
        Dictionary<string, string[]> errors)
    {
        if (fingerprints.Count > AppIdentifiers.MaxFingerprints)
        {
            errors[member] =
            [
                string.Create(CultureInfo.InvariantCulture, $"The list can have at most {AppIdentifiers.MaxFingerprints} fingerprints."),
            ];

            return [];
        }

        List<string> normalized = new(fingerprints.Count);

        foreach (string? raw in fingerprints)
        {
            string hex = (raw ?? string.Empty).Replace(":", string.Empty, StringComparison.Ordinal)
                .Replace(" ", string.Empty, StringComparison.Ordinal)
                .Trim()
                .ToUpperInvariant();

            if (hex.Length != 64 || !IsHex(hex))
            {
                errors[member] =
                [
                    "A signing certificate fingerprint is the SHA-256 digest: 64 hexadecimal "
                    + "characters, with or without colons.",
                ];

                return normalized;
            }

            char[] buffer = new char[95];
            int position = 0;

            for (int i = 0; i < 64; i += 2)
            {
                if (i > 0)
                {
                    buffer[position++] = ':';
                }

                buffer[position++] = hex[i];
                buffer[position++] = hex[i + 1];
            }

            normalized.Add(new string(buffer));
        }

        return normalized;
    }

    /// <summary>Whether every character is a hexadecimal digit.</summary>
    /// <param name="value">The candidate.</param>
    /// <returns><see langword="true"/> when the value is hexadecimal.</returns>
    private static bool IsHex(string value)
    {
        foreach (char c in value)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Trims a value, turning an empty result into <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value, or <see langword="null"/>.</returns>
    private static string? Trim(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Checks the identifiers that the association file of an iOS application has, apart from its bundle identifier.</summary>
    /// <param name="teamId">The team identifier of the request, if any.</param>
    /// <param name="appClipBundleId">The App Clip bundle identifier of the request, if any.</param>
    /// <param name="errors">Field errors collected so far.</param>
    /// <remarks>
    /// Nobody reads these identifiers for an Android application. But an answer has them, and the OpenAPI document gives them one
    /// form for both platforms.
    /// </remarks>
    private static void ValidateAppleIdentifiers(
        string? teamId,
        string? appClipBundleId,
        Dictionary<string, string[]> errors)
    {
        if (Trim(teamId) is { } team && !AppIdentifiers.IsTeamId(team))
        {
            errors["team_id"] = [AppIdentifiers.TeamIdRule];
        }

        if (Trim(appClipBundleId) is { } clip && !AppIdentifiers.IsIosBundleId(clip))
        {
            errors["app_clip_bundle_id"] = [AppIdentifiers.IosBundleIdRule];
        }
    }

    /// <summary>Puts a new store URL through the same check as the target of a short link.</summary>
    /// <param name="storeUrl">The trimmed URL, or <see langword="null"/> for none.</param>
    /// <param name="safety">The target URL safety pipeline.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The answer that refuses the request, or <see langword="null"/> when the URL can be stored.</returns>
    /// <remarks>
    /// The edge redirects visitors to this URL whenever a rule sends them to the store and names no
    /// URL of its own for their platform, so it is a redirect target like any other.
    /// </remarks>
    private static async Task<IResult?> RefuseUnsafeStoreUrlAsync(
        string? storeUrl,
        IUrlSafetyChecker safety,
        CancellationToken cancellationToken)
    {
        if (storeUrl is null)
        {
            return null;
        }

        UrlSafetyVerdict verdict = await safety.CheckAsync(storeUrl, cancellationToken);

        return verdict.Level == UrlSafetyLevel.Safe
            ? null
            : KyberwareProblem.Create(
                StatusCodes.Status422UnprocessableEntity,
                ProblemCodes.UnsafeTarget,
                "The store URL was refused.",
                string.Create(CultureInfo.InvariantCulture, $"The store URL was refused by the {verdict.Source} check: {verdict.Reason}"),
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [ProblemMembers.Errors] = new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["store_url"] = [verdict.Reason ?? "The store URL is not a permitted redirect destination."],
                    },
                });
    }
}
