using System.CommandLine;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// <c>kyberware apps add &lt;platform&gt; &lt;bundle-id&gt;</c>: registers an iOS or Android app
/// (<c>POST /api/v1/apps</c>) and pairs it with domains, so the association files of those domains
/// name it.
/// </summary>
/// <remarks>
/// <para>
/// The server checks neither the bundle id nor the team id nor the fingerprints, and a typo silently
/// breaks Universal Links and App Links, so every value is checked here before any request.
/// </para>
/// <para>
/// Without <c>--domain</c> or <c>--no-domain</c> the app is paired with the default domain, or the only
/// one; when there is none, several without a default, or the key may not read the domains, it is
/// paired with none and a note says how to pair it later.
/// </para>
/// </remarks>
internal sealed class AppAddCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Register an iOS or Android app.";

    /// <summary>The <c>&lt;platform&gt;</c> argument.</summary>
    private readonly Argument<string?> _platform = new("platform")
    {
        Description = "The platform of the app: ios or android.",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary>The <c>&lt;bundle-id&gt;</c> argument.</summary>
    private readonly Argument<string?> _bundleId = new("bundle-id")
    {
        Description = "The iOS bundle id or the Android package name, for example com.example.shop.",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--team-id &lt;id&gt;</c>.</summary>
    private readonly Option<string?> _teamId = AppOptions.TeamId(
        "The Apple team id, 10 letters and digits, for example ABCDE12345; developer.apple.com shows it under Membership."
            + " Required for iOS apps.");

    /// <summary><c>--fingerprint &lt;sha256&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _fingerprint = AppOptions.Fingerprint();

    /// <summary><c>--store-id &lt;id&gt;</c>.</summary>
    private readonly Option<string?> _storeId = AppOptions.StoreId(
        "The store id: the App Store id of an iOS app, for example 123456789, or the package name on Google Play.");

    /// <summary><c>--store-url &lt;url&gt;</c>.</summary>
    private readonly Option<string?> _storeUrl = AppOptions.StoreUrl(
        "The store page that links send people to who do not have the app yet.");

    /// <summary><c>--custom-scheme &lt;scheme&gt;</c>.</summary>
    private readonly Option<string?> _customScheme = AppOptions.CustomScheme(
        "A custom URL scheme of the app, for example shop; used only as a last resort.");

    /// <summary><c>--min-version &lt;version&gt;</c>.</summary>
    private readonly Option<string?> _minVersion = AppOptions.MinVersion(
        "The oldest app version that understands the links (stored for reference only).");

    /// <summary><c>--app-clip &lt;bundle-id&gt;</c>.</summary>
    private readonly Option<string?> _appClip = AppOptions.AppClip(
        "The bundle id of the App Clip, published in the Apple file. iOS only.");

    /// <summary><c>--domain &lt;host|id&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _domain = AppOptions.Domain();

    /// <summary><c>--no-domain</c>.</summary>
    private readonly Option<bool> _noDomain = AppOptions.NoDomain();

    /// <summary>Builds <c>kyberware apps add</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AppAddCommand add = new();
        Command command = new("add", Description);
        command.Arguments.Add(add._platform);
        command.Arguments.Add(add._bundleId);
        command.Options.Add(add._teamId);
        command.Options.Add(add._fingerprint);
        command.Options.Add(add._storeId);
        command.Options.Add(add._storeUrl);
        command.Options.Add(add._customScheme);
        command.Options.Add(add._minVersion);
        command.Options.Add(add._appClip);
        command.Options.Add(add._domain);
        command.Options.Add(add._noDomain);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => add.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>The hint of a 409 <c>app-taken</c>: change the app that is already registered.</summary>
    /// <param name="platform">The platform, <c>ios</c> or <c>android</c>.</param>
    /// <param name="bundleId">The bundle id as checked, which follows the grammar of the platform.</param>
    /// <returns>The hint.</returns>
    internal static string TakenHint(string platform, string bundleId) =>
        "Change the existing app with `kyberware apps edit " + platform + ":" + bundleId + "` instead of adding a second one.";

    /// <summary>Registers the app.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string? teamIdText = parse.GetValue(_teamId);
        string[]? fingerprintValues = parse.GetValue(_fingerprint);
        string? appClip = parse.GetValue(_appClip);
        string[]? domainValues = parse.GetValue(_domain);
        bool noDomain = parse.GetValue(_noDomain);

        // Every value is checked, in this order, before any request.
        string platform = AppInputs.ParsePlatform(parse.GetValue(_platform) ?? string.Empty);
        string bundleId = AppInputs.ParseBundleId(parse.GetValue(_bundleId) ?? string.Empty, platform);
        bool ios = string.Equals(platform, AppInputs.Ios, StringComparison.Ordinal);
        if (ios && string.IsNullOrWhiteSpace(teamIdText))
        {
            throw new CliException(
                "iOS apps need the Apple team id. Add --team-id, for example --team-id ABCDE12345.",
                ExitCodes.Usage);
        }

        if (!ios && teamIdText is not null)
        {
            throw new CliException("--team-id is for iOS apps.", ExitCodes.Usage);
        }

        if (!ios && appClip is not null)
        {
            throw new CliException("--app-clip is for iOS apps.", ExitCodes.Usage);
        }

        if (ios && AppOptions.Given(fingerprintValues))
        {
            throw new CliException("--fingerprint is for Android apps.", ExitCodes.Usage);
        }

        string? teamId = teamIdText is null ? null : AppInputs.ParseTeamId(teamIdText);
        IReadOnlyList<string> fingerprints = AppInputs.NormalizeFingerprints(fingerprintValues);
        bool domainGiven = AppOptions.Given(domainValues);
        if (domainGiven && noDomain)
        {
            throw new CliException("Use either --domain or --no-domain, not both.", ExitCodes.Usage);
        }

        IReadOnlyList<string> domainReferences = LinkOptionParsers.SplitList(domainValues);
        if (domainGiven && domainReferences.Count == 0)
        {
            throw new CliException("Name the domain, for example go.example.com.", ExitCodes.Usage);
        }

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResolver domains = new(api, AccessDenied.ReadDomains);

        List<Guid> domainIds = [];
        Action<IOutputWriter, string>? pairingNote = null;
        if (domainGiven)
        {
            foreach (string domainReference in domainReferences)
            {
                Guid id = await domains.ResolveIdAsync(domainReference, cancellationToken);
                if (!domainIds.Contains(id))
                {
                    domainIds.Add(id);
                }
            }
        }
        else if (!noDomain)
        {
            IReadOnlyList<DomainResponse>? all = await domains.TryListAsync(cancellationToken);
            if (all is null)
            {
                pairingNote = static (output, reference) => output.Warning(
                    "This key may not read domains, so the app was not paired with one. Pair it with `kyberware apps edit "
                        + reference + " --add-domain <host>`.");
            }
            else if (all.Count == 0)
            {
                pairingNote = static (output, reference) => output.Info(
                    "There is no domain yet. Pair the app once you add one: `kyberware apps edit " + reference + " --add-domain <host>`");
            }
            else if (DomainState.DefaultOf(all) is { } chosen)
            {
                domainIds.Add(chosen.Id);
            }
            else
            {
                pairingNote = static (output, reference) => output.Warning(
                    "Several domains and none is the default, so the app was not paired. Pair it with `kyberware apps edit "
                        + reference + " --add-domain <host>`.");
            }
        }

        // Read before the write, so a failed read cannot hide a registered app: the hosts of the
        // pairing and of the CSV row. When the list was read above it costs no request.
        IReadOnlyList<DomainResponse>? hosts = domainIds.Count > 0 || context.Output.Format == OutputFormat.Csv
            ? await domains.TryListAsync(cancellationToken)
            : null;

        CreateAppRequest request = new()
        {
            Platform = platform,
            BundleId = bundleId,
            TeamId = teamId,
            CertFingerprints = fingerprints,
            StoreId = Optional(parse.GetValue(_storeId)),
            StoreUrl = Optional(parse.GetValue(_storeUrl)),
            CustomScheme = Optional(parse.GetValue(_customScheme)),
            MinAppVersion = Optional(parse.GetValue(_minVersion)),
            AppClipBundleId = Optional(appClip),
            DomainIds = domainIds,
        };

        AppRegistration registration;
        try
        {
            registration = await AppOperations.RegisterAsync(api, request, cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 409
            && string.Equals(ex.Problem?.Type, ProblemCodes.AppTaken, StringComparison.Ordinal))
        {
            throw ProblemTranslator.WithHint(ex, TakenHint(platform, bundleId));
        }

        AppResponse app = registration.App;
        switch (context.Output.Format)
        {
            case OutputFormat.Csv:
                context.Output.WriteList([app], AppColumns.Csv(hosts));
                break;
            case OutputFormat.Json or OutputFormat.Yaml:
                context.Output.WriteObject(app);
                break;
        }

        context.Output.Success("App registered: " + AppDisplay.Title(app) + ".");
        pairingNote?.Invoke(context.Output, AppDisplay.Reference(app, null));
        AppOperations.WritePairing(context.Output, app, hosts);
        AppOperations.WriteProblems(context.Output, app, registration.DroppedDomainIds, null);
        AppOperations.WriteFingerprintNote(context.Output, app);
        AppOperations.WriteNext(context.Output, app, hosts);
        return ExitCodes.Success;
    }

    /// <summary>An optional text value: trimmed, or <see langword="null"/> (left out of the request) when it is blank.</summary>
    /// <param name="value">The value, or <see langword="null"/> when the option was not given.</param>
    /// <returns>The value to send, or <see langword="null"/>.</returns>
    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
