using Kyberware.Cli.Apps;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>
/// Finds registered apps by an app id, <c>ios:&lt;bundle id&gt;</c> or <c>android:&lt;bundle id&gt;</c>
/// for one platform, or a bare bundle id. The app list is read once per invocation
/// (<c>GET /api/v1/apps</c>, which needs the <c>apps:read</c> scope) and kept.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ResolveAsync"/> serves <c>--app</c> of the link commands: one app per platform whose
/// bundle id equals the value ignoring case. <see cref="ResolveOneAsync"/> serves the app commands,
/// which act on exactly one app: exact case first, because the server's unique index is
/// case-sensitive, and an ambiguous reference is refused.
/// </para>
/// <para>
/// A 403 becomes the failure of the forbidden factory the command passes in: the app commands name
/// what they need (<c>AccessDenied.ReadApps</c>, <c>AccessDenied.ChangeApps</c>), the link commands
/// keep <see cref="MissingScope"/>. <see cref="TryListAsync"/> answers <see langword="null"/> instead.
/// </para>
/// </remarks>
internal sealed class AppResolver
{
    /// <summary>The hint of every unknown app.</summary>
    internal const string ListHint = "`kyberware apps list` shows the registered apps.";

    /// <summary>The prefix that limits a bundle id to iOS.</summary>
    private const string IosPrefix = "ios:";

    /// <summary>The prefix that limits a bundle id to Android.</summary>
    private const string AndroidPrefix = "android:";

    /// <summary>The platform name of iOS apps.</summary>
    private const string Ios = "ios";

    /// <summary>The platform name of Android apps.</summary>
    private const string Android = "android";

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Turns a 403 into the failure the command shows.</summary>
    private readonly Func<Exception?, CliException> _forbidden;

    /// <summary>The app list once read.</summary>
    private IReadOnlyList<AppResponse>? _apps;

    /// <summary>The refusal of the app list, once the server answered 403.</summary>
    private KyberwareApiException? _refusal;

    /// <summary>Creates the resolver.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="forbidden">
    /// Turns a 403 into the failure to show, for example <c>AccessDenied.ReadApps</c>;
    /// <see langword="null"/> for <see cref="MissingScope"/>, the failure of the link commands.
    /// </param>
    public AppResolver(KyberwareApiClient api, Func<Exception?, CliException>? forbidden = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _forbidden = forbidden ?? new Func<Exception?, CliException>(MissingScope);
    }

    /// <summary>The registered apps of the workspace, read once.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The apps, ordered by platform and bundle id as the server lists them.</returns>
    /// <exception cref="CliException">The key may not list apps (the forbidden factory's failure).</exception>
    public async Task<IReadOnlyList<AppResponse>> ListAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<AppResponse>? apps = await TryListAsync(cancellationToken);
        return apps ?? throw _forbidden(_refusal);
    }

    /// <summary>
    /// The registered apps of the workspace, read once; a 403 is remembered and answered with
    /// <see langword="null"/>, also on every later call.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The apps, or <see langword="null"/> when the key may not list them.</returns>
    /// <exception cref="KyberwareApiException">The server refused the list for another reason than 403.</exception>
    /// <exception cref="CliException">The server could not be reached.</exception>
    public async Task<IReadOnlyList<AppResponse>?> TryListAsync(CancellationToken cancellationToken)
    {
        if (_apps is not null)
        {
            return _apps;
        }

        if (_refusal is not null)
        {
            return null;
        }

        try
        {
            PagedResponse<AppResponse> page = await _api.GetAsync<PagedResponse<AppResponse>>(AppApi.Apps, null, cancellationToken);
            _apps = page.Items;
            return _apps;
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            _refusal = ex;
            return null;
        }
    }

    /// <summary>Finds the apps an <c>--app</c> value names.</summary>
    /// <param name="reference">An app id, <c>ios:&lt;bundle id&gt;</c>, <c>android:&lt;bundle id&gt;</c> or a bundle id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One app per platform that matches; never empty.</returns>
    /// <exception cref="CliException">
    /// No app matches (exit code <see cref="ExitCodes.NotFound"/>), the value is empty (exit code
    /// <see cref="ExitCodes.Usage"/>) or the key may not read apps (the forbidden factory's failure).
    /// </exception>
    public async Task<IReadOnlyList<AppResponse>> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        string text = reference.Trim();
        if (text.Length == 0)
        {
            throw new CliException("Name the app.", ExitCodes.Usage, "Use its bundle id, for example --app com.example.shop.");
        }

        if (Guid.TryParse(text, out Guid id))
        {
            return [await GetAsync(id, text, cancellationToken)];
        }

        (string? platform, string bundleId) = Split(text);
        IReadOnlyList<AppResponse> apps = await ListAsync(cancellationToken);
        AppResponse[] matches = apps
            .Where(app => string.Equals(app.BundleId, bundleId, StringComparison.OrdinalIgnoreCase) && OnPlatform(app, platform))
            .ToArray();
        if (matches.Length == 0)
        {
            throw NoSuchBundleId(bundleId);
        }

        return matches;
    }

    /// <summary>Finds the one app an app command names.</summary>
    /// <param name="reference">
    /// An app id; <c>ios:&lt;bundle id&gt;</c> or <c>android:&lt;bundle id&gt;</c> (the prefix in any case);
    /// or a bundle id alone.
    /// </param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The app.</returns>
    /// <remarks>
    /// An id is read with <c>GET /api/v1/apps/{id}</c>. A bundle id is looked up in the list, limited to
    /// the platform of its prefix: bundle ids that equal it exactly win, and only when none does are they
    /// compared ignoring case.
    /// </remarks>
    /// <exception cref="CliException">
    /// The reference is empty (exit code <see cref="ExitCodes.Usage"/>); there is no such app (exit code
    /// <see cref="ExitCodes.NotFound"/>); several apps of one platform, or an iOS and an Android app,
    /// have the bundle id (exit code <see cref="ExitCodes.Usage"/>); or the key may not read apps (the
    /// forbidden factory's failure). A key pasted by mistake is not repeated.
    /// </exception>
    public async Task<AppResponse> ResolveOneAsync(string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        string text = reference.Trim();
        if (Guid.TryParse(text, out Guid id))
        {
            return await GetAsync(id, text, cancellationToken);
        }

        (string? platform, string bundleId) = Split(text);
        if (bundleId.Length == 0)
        {
            throw new CliException("Name the app, for example com.example.shop or ios:com.example.shop.", ExitCodes.Usage);
        }

        IReadOnlyList<AppResponse> apps = await ListAsync(cancellationToken);
        AppResponse[] candidates = apps.Where(app => OnPlatform(app, platform)).ToArray();
        AppResponse[] matches = candidates.Where(app => string.Equals(app.BundleId, bundleId, StringComparison.Ordinal)).ToArray();
        if (matches.Length == 0)
        {
            matches = candidates.Where(app => string.Equals(app.BundleId, bundleId, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        if (matches.Length == 0)
        {
            throw NoSuchBundleId(bundleId);
        }

        if (matches.Length == 1)
        {
            return matches[0];
        }

        string shown = ApiKeyShape.RedactKeys(bundleId);
        IGrouping<string, AppResponse>? twins = matches
            .GroupBy(app => app.Platform.Trim().ToLowerInvariant(), StringComparer.Ordinal)
            .OrderBy(group => PlatformOrder(group.Key))
            .FirstOrDefault(group => group.Count() > 1);
        if (twins is not null)
        {
            throw new CliException(
                "Several " + AppDisplay.PlatformName(twins.Key) + " apps have the bundle id " + shown + ": "
                    + string.Join(", ", twins.Select(app => TerminalText.Reveal(app.BundleId))) + ".",
                ExitCodes.Usage,
                "Name the app by its id; `kyberware apps list --json` shows the ids.");
        }

        throw new CliException(
            "The bundle id " + shown + " is registered for iOS and Android.",
            ExitCodes.Usage,
            "Name one: ios:" + shown + " or android:" + shown + ".");
    }

    /// <summary>
    /// The failure of the link commands for a key without the <c>apps:read</c> scope:
    /// <c>This API key lacks the apps:read scope, which --app needs to find the app.</c>
    /// </summary>
    /// <param name="cause">The refusal.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    internal static CliException MissingScope(Exception? cause) =>
        new(
            "This API key lacks the apps:read scope, which --app needs to find the app.",
            ExitCodes.Unauthorized,
            "Use a key with apps:read.",
            cause);

    /// <summary>Reads one app by its id.</summary>
    /// <param name="id">The app id.</param>
    /// <param name="text">The id as typed, for the message.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The app.</returns>
    /// <exception cref="CliException">
    /// There is no such app (<c>There is no app with the id &lt;id&gt;.</c>, exit code
    /// <see cref="ExitCodes.NotFound"/>), or the key may not read apps (the forbidden factory's failure).
    /// </exception>
    private async Task<AppResponse> GetAsync(Guid id, string text, CancellationToken cancellationToken)
    {
        try
        {
            return await _api.GetAsync<AppResponse>(AppApi.App(id), null, cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw new CliException("There is no app with the id " + text + ".", ExitCodes.NotFound, ListHint, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw _forbidden(ex);
        }
    }

    /// <summary>Splits a reference into the platform of its prefix and the bundle id.</summary>
    /// <param name="text">The trimmed reference.</param>
    /// <returns>
    /// <c>ios</c> or <c>android</c> for a prefix (any case), else <see langword="null"/>; and the bundle id, trimmed.
    /// </returns>
    private static (string? Platform, string BundleId) Split(string text)
    {
        if (text.StartsWith(IosPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return (Ios, text[IosPrefix.Length..].Trim());
        }

        if (text.StartsWith(AndroidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return (Android, text[AndroidPrefix.Length..].Trim());
        }

        return (null, text);
    }

    /// <summary>Whether an app is on a platform.</summary>
    /// <param name="app">The app.</param>
    /// <param name="platform">The platform, or <see langword="null"/> for any.</param>
    /// <returns><see langword="true"/> when the platforms are equal ignoring case, or no platform was named.</returns>
    private static bool OnPlatform(AppResponse app, string? platform) =>
        platform is null || string.Equals(app.Platform.Trim(), platform, StringComparison.OrdinalIgnoreCase);

    /// <summary>The order in which platforms are named: iOS first, then Android, then any other.</summary>
    /// <param name="platform">The lower-case platform.</param>
    /// <returns>The rank.</returns>
    private static int PlatformOrder(string platform) => platform switch
    {
        Ios => 0,
        Android => 1,
        _ => 2,
    };

    /// <summary>The failure for a bundle id no app has: <c>There is no app with the bundle id &lt;x&gt; in this workspace.</c></summary>
    /// <param name="bundleId">The bundle id as typed.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.NotFound"/> and <see cref="ListHint"/>.</returns>
    private static CliException NoSuchBundleId(string bundleId) =>
        new(
            "There is no app with the bundle id " + ApiKeyShape.RedactKeys(bundleId) + " in this workspace.",
            ExitCodes.NotFound,
            ListHint);
}
