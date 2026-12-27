using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Overview;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// Step 3 of <c>kyberware setup</c>, the app: in a workspace with apps, offers to pair the domain with
/// the first app of each platform that has none paired with it, then names the problems of every app;
/// in a workspace without apps, asks for one app after another and registers them paired with the
/// domain. After an app was added or paired, it offers the association check of an active domain.
/// </summary>
internal static class SetupAppStep
{
    /// <summary>The platforms in the order the step looks at them.</summary>
    private static readonly string[] Platforms = [AppInputs.Ios, AppInputs.Android];

    /// <summary>Runs the step.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the step is done.</returns>
    /// <exception cref="CliException">The key may not change apps or check domains, or the server could not be reached.</exception>
    /// <exception cref="KyberwareApiException">A write failed in a way that stops setup.</exception>
    public static async Task RunAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wizard);

        DomainResponse? domain = wizard.Domain;
        bool changed;
        if (wizard.Apps.Count > 0)
        {
            wizard.Output.Success(SetupChecklist.AppLabel + ": " + Summary(wizard.Apps));
            changed = domain is not null && await PairAsync(wizard, domain, cancellationToken);
            foreach (AppResponse app in wizard.Apps)
            {
                AppOperations.WriteProblems(wizard.Output, app, [], wizard.Apps);
            }
        }
        else
        {
            changed = await AddAppsAsync(wizard, domain, cancellationToken);
        }

        if (changed && wizard.Domain is { IsActive: true } active)
        {
            await SetupDnsStep.CheckAssociationAsync(wizard, active, SetupQuestions.CheckAppFiles(active.Host), cancellationToken);
        }
    }

    /// <summary>
    /// The text of the done line: the title of the first app, and how many more there are, as the
    /// <c>ok</c> text of <see cref="SetupChecklist.AppItem"/>.
    /// </summary>
    /// <param name="apps">The apps, not empty.</param>
    /// <returns>For example <c>iOS · com.example.shop, and 1 more</c>.</returns>
    private static string Summary(List<AppResponse> apps) =>
        AppDisplay.Title(apps[0])
        + (apps.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $", and {apps.Count - 1} more") : string.Empty);

    /// <summary>
    /// Offers to pair the domain with the first app of each platform that has apps but none paired with
    /// it: one question for all of them, then <c>PATCH /api/v1/apps/{id}</c> with the domain added to
    /// <c>domain_ids</c> per app. A refused pairing is shown and the question asked again for the apps
    /// still unpaired.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>Whether an app was paired.</returns>
    private static async Task<bool> PairAsync(SetupWizard wizard, DomainResponse domain, CancellationToken cancellationToken)
    {
        bool paired = false;
        while (true)
        {
            List<AppResponse> unpaired = Unpaired(wizard, domain);
            if (unpaired.Count == 0)
            {
                return paired;
            }

            string question = SetupQuestions.Pair(unpaired.Select(AppDisplay.Title), domain.Host);
            if (!await wizard.Prompt.ConfirmAsync(question, true, cancellationToken))
            {
                return paired;
            }

            bool rejected = false;
            foreach (AppResponse app in unpaired)
            {
                AppResponse updated;
                try
                {
                    updated = await PatchDomainsAsync(wizard, app, [.. (app.DomainIds ?? []), domain.Id], cancellationToken);
                }
                catch (KyberwareApiException ex) when (SetupWizard.IsRejection(ex))
                {
                    wizard.WriteRejected(ex);
                    rejected = true;
                    continue;
                }

                wizard.SetApp(updated);
                wizard.Output.Success(AppDisplay.Title(updated) + " is paired with " + domain.Host + ".");
                paired = true;
            }

            if (!rejected)
            {
                return paired;
            }
        }
    }

    /// <summary>The first app of each platform, iOS first, that has apps but none of them paired with the domain.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain.</param>
    /// <returns>The apps, at most one per platform.</returns>
    private static List<AppResponse> Unpaired(SetupWizard wizard, DomainResponse domain)
    {
        List<AppResponse> unpaired = [];
        foreach (string platform in Platforms)
        {
            List<AppResponse> apps = wizard.AppsOf(platform);
            if (apps.Count > 0 && !apps.Exists(app => SetupWizard.IsPaired(app, domain)))
            {
                unpaired.Add(apps[0]);
            }
        }

        return unpaired;
    }

    /// <summary>
    /// Asks whether to add an app; on yes registers apps until the user wants no further one, on no
    /// points to <c>kyberware apps add</c>.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain new apps are paired with, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>Whether an app was added.</returns>
    private static async Task<bool> AddAppsAsync(SetupWizard wizard, DomainResponse? domain, CancellationToken cancellationToken)
    {
        if (!await wizard.Prompt.ConfirmAsync(SetupQuestions.AddApp, true, cancellationToken))
        {
            wizard.Output.Info(
                "Skipped. Add it later: `kyberware apps add ios <bundle-id> --team-id <team-id>` or"
                    + " `kyberware apps add android <package-name> --fingerprint <sha256>`");
            return false;
        }

        do
        {
            await RegisterAsync(wizard, domain, cancellationToken);
        }
        while (await wizard.Prompt.ConfirmAsync(SetupQuestions.AnotherApp, false, cancellationToken));

        return true;
    }

    /// <summary>
    /// Asks for an app and registers it paired with the domain (<c>POST /api/v1/apps</c>), asking every
    /// question again after a refusal (409 <c>app-taken</c> with the command that changes the existing
    /// app); then writes the success line, the app's problems and the fingerprint note.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain the app is paired with, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the app was registered.</returns>
    private static async Task RegisterAsync(SetupWizard wizard, DomainResponse? domain, CancellationToken cancellationToken)
    {
        while (true)
        {
            CreateAppRequest request = await AskAppAsync(wizard, domain, cancellationToken);
            AppRegistration registration;
            try
            {
                registration = await AppOperations.RegisterAsync(wizard.Api, request, cancellationToken);
            }
            catch (KyberwareApiException ex) when (SetupWizard.IsProblem(ex, ProblemCodes.AppTaken))
            {
                wizard.WriteRejected(ProblemTranslator.WithHint(
                    ex,
                    "Change the existing app with `kyberware apps edit " + request.Platform + ":" + request.BundleId
                        + "` instead of adding a second one."));
                continue;
            }
            catch (KyberwareApiException ex) when (SetupWizard.IsRejection(ex))
            {
                wizard.WriteRejected(ex);
                continue;
            }

            AppResponse app = registration.App;
            wizard.SetApp(app);
            string pairing = domain is not null && SetupWizard.IsPaired(app, domain) ? ", paired with " + domain.Host : string.Empty;
            wizard.Output.Success("App registered: " + AppDisplay.Title(app) + pairing + ".");
            AppOperations.WriteProblems(wizard.Output, app, registration.DroppedDomainIds, wizard.Apps);
            AppOperations.WriteFingerprintNote(wizard.Output, app);
            return;
        }
    }

    /// <summary>
    /// Asks the questions of one app, each until its answer is valid: the platform, then for iOS the
    /// bundle id, the team id and the App Store id (optional), for Android the package name and the
    /// signing certificate fingerprint (optional).
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain the app is paired with, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The request that registers the app.</returns>
    private static async Task<CreateAppRequest> AskAppAsync(SetupWizard wizard, DomainResponse? domain, CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> domainIds = domain is null ? [] : [domain.Id];
        string platform = await wizard.AskUntilValidAsync(SetupQuestions.Platform, AppInputs.ParsePlatform, cancellationToken);
        if (string.Equals(platform, AppInputs.Ios, StringComparison.Ordinal))
        {
            string bundleId = await wizard.AskUntilValidAsync(
                SetupQuestions.BundleId,
                text => AppInputs.ParseBundleId(text, AppInputs.Ios),
                cancellationToken);
            string teamId = await wizard.AskUntilValidAsync(SetupQuestions.TeamId, AppInputs.ParseTeamId, cancellationToken);
            string? storeId = await AskAppStoreIdAsync(wizard, cancellationToken);
            return new CreateAppRequest
            {
                Platform = AppInputs.Ios,
                BundleId = bundleId,
                TeamId = teamId,
                StoreId = storeId,
                DomainIds = domainIds,
            };
        }

        string packageName = await wizard.AskUntilValidAsync(
            SetupQuestions.PackageName,
            text => AppInputs.ParseBundleId(text, AppInputs.Android),
            cancellationToken);
        IReadOnlyList<string> fingerprints = await AskFingerprintsAsync(wizard, cancellationToken);
        return new CreateAppRequest
        {
            Platform = AppInputs.Android,
            BundleId = packageName,
            CertFingerprints = fingerprints,
            DomainIds = domainIds,
        };
    }

    /// <summary>
    /// Asks for the App Store id of an iOS app until the answer is empty or a numeric id
    /// (<see cref="AppInputs.NumericAppStoreId"/>, <c>id</c> prefix allowed).
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The digits, or <see langword="null"/> when the question was skipped.</returns>
    private static async Task<string?> AskAppStoreIdAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        while (true)
        {
            string answer = (await wizard.Prompt.AskOptionalAsync(SetupQuestions.AppStoreId, string.Empty, cancellationToken)).Trim();
            if (answer.Length == 0)
            {
                return null;
            }

            if (AppInputs.NumericAppStoreId(answer) is { } digits)
            {
                return digits;
            }

            wizard.Output.Warning("Type only the digits, for example 123456789.");
        }
    }

    /// <summary>
    /// Asks for the signing certificate fingerprint of an Android app until the answer is empty or
    /// holds SHA-256 fingerprints (<see cref="AppInputs.NormalizeFingerprints"/>, comma lists allowed).
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The fingerprints in the stored form; empty when the question was skipped.</returns>
    private static async Task<IReadOnlyList<string>> AskFingerprintsAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        while (true)
        {
            string answer = (await wizard.Prompt.AskOptionalAsync(SetupQuestions.Fingerprint, string.Empty, cancellationToken)).Trim();
            if (answer.Length == 0)
            {
                return [];
            }

            try
            {
                return AppInputs.NormalizeFingerprints([answer]);
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.Usage)
            {
                wizard.Output.Warning(ex.Message);
            }
        }
    }

    /// <summary>
    /// Replaces the domains of an app: <c>PATCH /api/v1/apps/{id}</c> with <c>{"domain_ids":[…]}</c> and a
    /// new <c>Idempotency-Key</c>.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="app">The app.</param>
    /// <param name="domainIds">Every domain the app is paired with afterwards.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The app as the server answered.</returns>
    /// <exception cref="CliException">The key may not change apps (<see cref="AccessDenied.ChangeApps"/>).</exception>
    private static async Task<AppResponse> PatchDomainsAsync(
        SetupWizard wizard,
        AppResponse app,
        IReadOnlyList<Guid> domainIds,
        CancellationToken cancellationToken)
    {
        try
        {
            return await wizard.Api.SendAsync<UpdateAppRequest, AppResponse>(
                HttpMethod.Patch,
                AppApi.App(app.Id),
                new UpdateAppRequest { DomainIds = Change.IfNotNull(domainIds) },
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeApps(ex);
        }
    }
}
