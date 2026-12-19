using System.CommandLine;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// <c>kyberware apps edit &lt;app&gt;</c>: changes the members the options name and nothing else
/// (<c>PATCH /api/v1/apps/{id}</c>).
/// </summary>
/// <remarks>
/// <para>
/// Text options take <c>""</c> to clear a member, except the team id, which an iOS app cannot be
/// without. <c>--fingerprints</c> and <c>--domains</c> replace the whole list; <c>--add-…</c> and
/// <c>--remove-…</c> change the current list, removing first, so naming one value in both keeps it.
/// Fingerprints are compared in the form the server stores them, domains by id after their hosts are
/// looked up.
/// </para>
/// <para>
/// Only the members that differ from the app are sent (<see cref="AppChanges"/>); when none does,
/// nothing is sent. The checks that need no request run first; the platform rules once the app is known.
/// </para>
/// </remarks>
internal sealed class AppEditCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Change an app. Only the options you give change.";

    /// <summary>The <c>&lt;app&gt;</c> argument.</summary>
    private readonly Argument<string?> _app = AppArgument.Create();

    /// <summary><c>--team-id &lt;id&gt;</c>.</summary>
    private readonly Option<string?> _teamId = AppOptions.TeamId(
        "The Apple team id, 10 letters and digits, for example ABCDE12345. iOS only; it cannot be removed.");

    /// <summary><c>--fingerprints &lt;list&gt;</c>.</summary>
    private readonly Option<string?> _fingerprints = AppOptions.Fingerprints();

    /// <summary><c>--add-fingerprint &lt;sha256&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _addFingerprint = AppOptions.AddFingerprint();

    /// <summary><c>--remove-fingerprint &lt;sha256&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _removeFingerprint = AppOptions.RemoveFingerprint();

    /// <summary><c>--play-signing-fingerprints &lt;list&gt;</c>.</summary>
    private readonly Option<string?> _playSigning = AppOptions.PlaySigningFingerprints();

    /// <summary><c>--store-id &lt;id&gt;</c>.</summary>
    private readonly Option<string?> _storeId = AppOptions.StoreId(
        "The store id: the App Store id of an iOS app, for example 123456789, or the package name on Google Play. \"\" removes it.");

    /// <summary><c>--store-url &lt;url&gt;</c>.</summary>
    private readonly Option<string?> _storeUrl = AppOptions.StoreUrl(
        "The store page that links send people to who do not have the app yet. \"\" removes it.");

    /// <summary><c>--custom-scheme &lt;scheme&gt;</c>.</summary>
    private readonly Option<string?> _customScheme = AppOptions.CustomScheme(
        "A custom URL scheme of the app, for example shop; used only as a last resort. \"\" removes it.");

    /// <summary><c>--min-version &lt;version&gt;</c>.</summary>
    private readonly Option<string?> _minVersion = AppOptions.MinVersion(
        "The oldest app version that understands the links (stored for reference only). \"\" removes it.");

    /// <summary><c>--app-clip &lt;bundle-id&gt;</c>.</summary>
    private readonly Option<string?> _appClip = AppOptions.AppClip(
        "The bundle id of the App Clip, published in the Apple file. iOS only; \"\" removes it.");

    /// <summary><c>--domains &lt;list&gt;</c>.</summary>
    private readonly Option<string?> _domains = AppOptions.Domains();

    /// <summary><c>--add-domain &lt;host|id&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _addDomain = AppOptions.AddDomain();

    /// <summary><c>--remove-domain &lt;host|id&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _removeDomain = AppOptions.RemoveDomain();

    /// <summary>Builds <c>kyberware apps edit</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AppEditCommand edit = new();
        Command command = new("edit", Description);
        command.Arguments.Add(edit._app);
        command.Options.Add(edit._teamId);
        command.Options.Add(edit._fingerprints);
        command.Options.Add(edit._addFingerprint);
        command.Options.Add(edit._removeFingerprint);
        command.Options.Add(edit._playSigning);
        command.Options.Add(edit._storeId);
        command.Options.Add(edit._storeUrl);
        command.Options.Add(edit._customScheme);
        command.Options.Add(edit._minVersion);
        command.Options.Add(edit._appClip);
        command.Options.Add(edit._domains);
        command.Options.Add(edit._addDomain);
        command.Options.Add(edit._removeDomain);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => edit.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Changes the app.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string reference = parse.GetValue(_app) ?? string.Empty;
        string? teamIdText = parse.GetValue(_teamId);
        string? fingerprintsText = parse.GetValue(_fingerprints);
        string[]? addFingerprintValues = parse.GetValue(_addFingerprint);
        string[]? removeFingerprintValues = parse.GetValue(_removeFingerprint);
        string? playSigningText = parse.GetValue(_playSigning);
        string? storeId = parse.GetValue(_storeId);
        string? storeUrl = parse.GetValue(_storeUrl);
        string? customScheme = parse.GetValue(_customScheme);
        string? minVersion = parse.GetValue(_minVersion);
        string? appClip = parse.GetValue(_appClip);
        string? domainsText = parse.GetValue(_domains);
        string[]? addDomainValues = parse.GetValue(_addDomain);
        string[]? removeDomainValues = parse.GetValue(_removeDomain);

        bool addsFingerprints = AppOptions.Given(addFingerprintValues);
        bool removesFingerprints = AppOptions.Given(removeFingerprintValues);
        bool addsDomains = AppOptions.Given(addDomainValues);
        bool removesDomains = AppOptions.Given(removeDomainValues);
        bool anything = teamIdText is not null || fingerprintsText is not null || addsFingerprints || removesFingerprints
            || playSigningText is not null || storeId is not null || storeUrl is not null || customScheme is not null
            || minVersion is not null || appClip is not null || domainsText is not null || addsDomains || removesDomains;
        if (!anything)
        {
            throw new CliException("Nothing to change. Name at least one option, for example --store-url.", ExitCodes.Usage);
        }

        Exclusive(fingerprintsText is not null, "--fingerprints", addsFingerprints, "--add-fingerprint");
        Exclusive(fingerprintsText is not null, "--fingerprints", removesFingerprints, "--remove-fingerprint");
        Exclusive(domainsText is not null, "--domains", addsDomains, "--add-domain");
        Exclusive(domainsText is not null, "--domains", removesDomains, "--remove-domain");

        // Values that can be checked without a request.
        string? teamId = string.IsNullOrWhiteSpace(teamIdText) ? null : AppInputs.ParseTeamId(teamIdText);
        IReadOnlyList<string>? replaceFingerprints = fingerprintsText is null ? null : AppInputs.NormalizeFingerprints([fingerprintsText]);
        IReadOnlyList<string> addFingerprints = AppInputs.NormalizeFingerprints(addFingerprintValues);
        IReadOnlyList<string> removeFingerprints = AppInputs.NormalizeFingerprints(removeFingerprintValues);
        IReadOnlyList<string>? playSigning = playSigningText is null ? null : AppInputs.NormalizeFingerprints([playSigningText]);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        (AppResponse app, IReadOnlyList<AppResponse>? all) =
            await AppArgument.ResolveAsync(new AppResolver(api, AccessDenied.ChangeApps), reference, cancellationToken);

        bool ios = AppColumns.IsIos(app);
        bool android = AppColumns.IsAndroid(app);
        ForPlatform(ios, teamIdText is not null, "--team-id is for iOS apps.");
        ForPlatform(ios, appClip is not null, "--app-clip is for iOS apps.");
        ForPlatform(android, fingerprintsText is not null, "--fingerprints is for Android apps.");
        ForPlatform(android, addsFingerprints, "--add-fingerprint is for Android apps.");
        ForPlatform(android, removesFingerprints, "--remove-fingerprint is for Android apps.");
        ForPlatform(android, playSigningText is not null, "--play-signing-fingerprints is for Android apps.");
        if (teamIdText is not null && teamId is null)
        {
            throw new CliException("An iOS app needs its Apple team id; it cannot be cleared.", ExitCodes.Usage);
        }

        DomainResolver domains = new(api, AccessDenied.ReadDomains);
        AppChanges changes = new(app);
        if (teamId is not null)
        {
            changes.SetTeamId(teamId);
        }

        if (replaceFingerprints is not null)
        {
            changes.SetFingerprints(replaceFingerprints);
        }
        else if (addsFingerprints || removesFingerprints)
        {
            changes.SetFingerprints(MergeFingerprints(AppColumns.Fingerprints(app), addFingerprints, removeFingerprints));
        }

        if (playSigning is not null)
        {
            changes.SetPlaySigningFingerprints(playSigning);
        }

        SetText(storeId, changes.SetStoreId);
        SetText(storeUrl, changes.SetStoreUrl);
        SetText(customScheme, changes.SetCustomScheme);
        SetText(minVersion, changes.SetMinVersion);
        SetText(appClip, changes.SetAppClip);

        if (domainsText is not null)
        {
            changes.SetDomainIds(await ResolveDomainsAsync(domains, [domainsText], cancellationToken));
        }
        else if (addsDomains || removesDomains)
        {
            List<Guid> removed = await ResolveDomainsAsync(domains, removeDomainValues, cancellationToken);
            List<Guid> added = await ResolveDomainsAsync(domains, addDomainValues, cancellationToken);
            List<Guid> next = [.. AppColumns.DomainIds(app).Distinct().Where(id => !removed.Contains(id))];
            foreach (Guid id in added)
            {
                if (!next.Contains(id))
                {
                    next.Add(id);
                }
            }

            changes.SetDomainIds(next);
        }

        // Read before the write, so a failed read cannot hide a saved change: the hosts of the CSV row.
        IReadOnlyList<DomainResponse>? hosts = context.Output.Format == OutputFormat.Csv
            ? await domains.TryListAsync(cancellationToken)
            : null;

        if (!changes.HasChanges)
        {
            WriteDocument(context, app, hosts);
            context.Output.Info("App " + AppDisplay.Reference(app, all) + " already has these values, so nothing was saved.");
            return ExitCodes.Success;
        }

        AppResponse updated;
        try
        {
            updated = await api.SendAsync<UpdateAppRequest, AppResponse>(
                HttpMethod.Patch,
                AppApi.App(app.Id),
                changes.ToRequest(),
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeApps(ex);
        }

        WriteDocument(context, updated, hosts);
        context.Output.Success("App " + AppDisplay.Reference(updated, all) + " updated.");
        context.Output.Info("Changed: " + string.Join(", ", changes.Names) + ".");
        IReadOnlyList<Guid> dropped = changes.DomainIds is { } sent ? AppOperations.DroppedDomainIds(sent, updated) : [];
        AppOperations.WriteProblems(context.Output, updated, dropped, all);
        if (changes.ChangesFingerprints)
        {
            AppOperations.WriteFingerprintNote(context.Output, updated);
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The fingerprints after <c>--remove-fingerprint</c> and then <c>--add-fingerprint</c>, compared in
    /// the form the server stores them.
    /// </summary>
    /// <param name="current">The fingerprints of the app.</param>
    /// <param name="add">The fingerprints to add, normalized.</param>
    /// <param name="remove">The fingerprints to remove, normalized.</param>
    /// <returns>The new fingerprints: the current ones that stay, in their order, then the added ones.</returns>
    internal static List<string> MergeFingerprints(IReadOnlyList<string> current, IReadOnlyList<string> add, IReadOnlyList<string> remove)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);

        HashSet<string> removed = new(remove.Select(AppChanges.Canonical), StringComparer.Ordinal);
        List<string> next = [.. current.Where(fingerprint => !removed.Contains(AppChanges.Canonical(fingerprint)))];
        HashSet<string> present = new(next.Select(AppChanges.Canonical), StringComparer.Ordinal);
        foreach (string fingerprint in add)
        {
            if (present.Add(AppChanges.Canonical(fingerprint)))
            {
                next.Add(fingerprint);
            }
        }

        return next;
    }

    /// <summary>Stops when two options that exclude each other were both given.</summary>
    /// <param name="first">Whether the first option was given.</param>
    /// <param name="firstName">The first option.</param>
    /// <param name="second">Whether the second option was given.</param>
    /// <param name="secondName">The second option.</param>
    /// <exception cref="CliException">Both were given (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static void Exclusive(bool first, string firstName, bool second, string secondName)
    {
        if (first && second)
        {
            throw new CliException("Use either " + firstName + " or " + secondName + ", not both.", ExitCodes.Usage);
        }
    }

    /// <summary>Stops when an option of one platform was given for an app of another.</summary>
    /// <param name="fits">Whether the app is of the option's platform.</param>
    /// <param name="given">Whether the option was given.</param>
    /// <param name="message">The message, for example <c>--team-id is for iOS apps.</c></param>
    /// <exception cref="CliException">The option does not fit the app (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static void ForPlatform(bool fits, bool given, string message)
    {
        if (given && !fits)
        {
            throw new CliException(message, ExitCodes.Usage);
        }
    }

    /// <summary>Hands a text option to its setter when it was given.</summary>
    /// <param name="value">The value, or <see langword="null"/> when the option was not given.</param>
    /// <param name="set">The setter of <see cref="AppChanges"/>.</param>
    private static void SetText(string? value, Action<string> set)
    {
        if (value is not null)
        {
            set(value);
        }
    }

    /// <summary>
    /// The domain ids of the values of a domain option: ids as they are, hosts looked up in the domain
    /// list; each id once, in the order given.
    /// </summary>
    /// <param name="domains">The domain resolver.</param>
    /// <param name="values">The values of the option; each may hold a comma list.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The ids.</returns>
    /// <exception cref="CliException">A host is not a domain of the workspace, or the key may not read domains.</exception>
    private static async Task<List<Guid>> ResolveDomainsAsync(
        DomainResolver domains,
        IEnumerable<string>? values,
        CancellationToken cancellationToken)
    {
        List<Guid> ids = [];
        foreach (string value in LinkOptionParsers.SplitList(values))
        {
            Guid id = await domains.ResolveIdAsync(value, cancellationToken);
            if (!ids.Contains(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>Writes the app in the JSON, YAML and CSV formats; the table format shows status lines only.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="app">The app.</param>
    /// <param name="hosts">The domains of the workspace, for the CSV row, or <see langword="null"/>.</param>
    private static void WriteDocument(CliContext context, AppResponse app, IReadOnlyList<DomainResponse>? hosts)
    {
        switch (context.Output.Format)
        {
            case OutputFormat.Csv:
                context.Output.WriteList([app], AppColumns.Csv(hosts));
                break;
            case OutputFormat.Json or OutputFormat.Yaml:
                context.Output.WriteObject(app);
                break;
        }
    }
}
