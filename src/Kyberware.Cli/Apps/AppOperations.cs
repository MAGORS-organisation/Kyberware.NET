using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Apps;

/// <summary>
/// Registers an app and writes what <c>apps add</c>, <c>apps edit</c> and <c>setup</c> say about it:
/// its pairing, the problems the server or the CLI sees, the fingerprint note and the next step.
/// </summary>
/// <remarks>
/// The writers produce status lines only (<see cref="IOutputWriter.Info"/> and
/// <see cref="IOutputWriter.Warning"/>); in the machine formats those go to standard error, so the
/// caller decides whether to call them there.
/// </remarks>
internal static class AppOperations
{
    /// <summary>The note after fingerprints were registered or changed.</summary>
    public const string FingerprintNote =
        "The fingerprint must belong to the app signing key from Play Console (Test and release, App integrity), not to your upload key.";

    /// <summary>Registers an app: <c>POST /api/v1/apps</c> with a fresh idempotency key.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="request">The app to register.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The registered app and the domain ids the server did not pair.</returns>
    /// <exception cref="CliException">The key may not change apps (<c>AccessDenied.ChangeApps</c>, exit code 4).</exception>
    /// <exception cref="KyberwareApiException">
    /// Any other refusal, for example 409 <c>app-taken</c>, which the caller turns into its concrete hint.
    /// </exception>
    public static async Task<AppRegistration> RegisterAsync(
        KyberwareApiClient api,
        CreateAppRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(request);

        AppResponse app;
        try
        {
            app = await api.SendAsync<CreateAppRequest, AppResponse>(
                HttpMethod.Post,
                AppApi.Apps,
                request,
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeApps(ex);
        }

        return new AppRegistration(app, DroppedDomainIds(request.DomainIds ?? [], app));
    }

    /// <summary>The sent domain ids the server did not pair: it silently drops unknown and foreign ids.</summary>
    /// <param name="sent">The domain ids sent in <c>domain_ids</c>.</param>
    /// <param name="app">The app as the server answered.</param>
    /// <returns>The ids missing from the app's <c>domain_ids</c>, each once, in the order sent.</returns>
    public static IReadOnlyList<Guid> DroppedDomainIds(IReadOnlyList<Guid> sent, AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(app);

        IReadOnlyList<Guid> paired = app.DomainIds ?? [];
        return [.. sent.Distinct().Where(id => !paired.Contains(id))];
    }

    /// <summary>
    /// Writes the problems of an app, each as a Warning: the domain ids the server did not pair, every
    /// warning the server sent, and for an iOS app the missing store page
    /// (<see cref="AppDisplay.StoreText"/> is <see cref="AppDisplay.Missing"/>).
    /// </summary>
    /// <param name="output">The output.</param>
    /// <param name="app">The app.</param>
    /// <param name="dropped">The domain ids the server did not pair, or an empty list.</param>
    /// <param name="all">Every app of the workspace, for <see cref="AppDisplay.Reference"/>, or <see langword="null"/>.</param>
    public static void WriteProblems(
        IOutputWriter output,
        AppResponse app,
        IReadOnlyList<Guid> dropped,
        IReadOnlyList<AppResponse>? all)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(dropped);

        if (dropped.Count > 0)
        {
            output.Warning(
                "The server did not pair the app with " + string.Join(", ", dropped.Select(FormatId))
                    + ": they are not domains of this workspace.");
        }

        foreach (string warning in app.Warnings ?? [])
        {
            if (!string.IsNullOrWhiteSpace(warning))
            {
                output.Warning(warning.Trim());
            }
        }

        if (IsPlatform(app, AppInputs.Ios) && string.Equals(AppDisplay.StoreText(app), AppDisplay.Missing, StringComparison.Ordinal))
        {
            output.Warning(
                "Links cannot send iPhone users to the App Store yet: the app has neither a store URL nor a numeric App Store id."
                    + " Set one with `kyberware apps edit " + AppDisplay.Reference(app, all) + " --store-url <url>`.");
        }
    }

    /// <summary>Writes Info <c>Paired with &lt;hosts&gt;.</c> when the app is paired with a domain.</summary>
    /// <param name="output">The output.</param>
    /// <param name="app">The app.</param>
    /// <param name="domains">
    /// The domains of the workspace, for their hosts, or <see langword="null"/> when unknown; a domain the
    /// list does not hold is named by its id.
    /// </param>
    public static void WritePairing(IOutputWriter output, AppResponse app, IReadOnlyList<DomainResponse>? domains)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(app);

        List<string> hosts = PairedHosts(app, domains);
        if (hosts.Count > 0)
        {
            output.Info("Paired with " + string.Join(", ", hosts) + ".");
        }
    }

    /// <summary>Writes <see cref="FingerprintNote"/> as Info for an Android app with fingerprints.</summary>
    /// <param name="output">The output.</param>
    /// <param name="app">The app.</param>
    public static void WriteFingerprintNote(IOutputWriter output, AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(app);

        if (IsPlatform(app, AppInputs.Android) && app.CertFingerprints is { Count: > 0 })
        {
            output.Info(FingerprintNote);
        }
    }

    /// <summary>
    /// Writes Info <c>Next: `kyberware domains verify &lt;first host&gt;` checks the app association file.</c>
    /// when the app is paired with a domain.
    /// </summary>
    /// <param name="output">The output.</param>
    /// <param name="app">The app.</param>
    /// <param name="domains">The domains of the workspace, or <see langword="null"/> when unknown (the domain is then named by its id).</param>
    public static void WriteNext(IOutputWriter output, AppResponse app, IReadOnlyList<DomainResponse>? domains)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(app);

        List<string> hosts = PairedHosts(app, domains);
        if (hosts.Count > 0)
        {
            output.Info("Next: `kyberware domains verify " + hosts[0] + "` checks the app association file.");
        }
    }

    /// <summary>
    /// The domains an app is paired with: the hosts the domain list knows, in its order (by host), then
    /// the ids it does not know, in the app's order.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <param name="domains">The domains of the workspace, or <see langword="null"/>.</param>
    /// <returns>The hosts and ids.</returns>
    private static List<string> PairedHosts(AppResponse app, IReadOnlyList<DomainResponse>? domains)
    {
        IReadOnlyList<Guid> paired = app.DomainIds ?? [];
        List<string> names = [];
        if (domains is not null)
        {
            names.AddRange(domains.Where(domain => paired.Contains(domain.Id)).Select(domain => domain.Host));
        }

        foreach (Guid id in paired.Distinct())
        {
            if (domains is null || !domains.Any(domain => domain.Id == id))
            {
                names.Add(FormatId(id));
            }
        }

        return names;
    }

    /// <summary>Whether an app is of a platform, ignoring case and surrounding spaces.</summary>
    /// <param name="app">The app.</param>
    /// <param name="platform">The platform, <see cref="AppInputs.Ios"/> or <see cref="AppInputs.Android"/>.</param>
    /// <returns><see langword="true"/> for that platform.</returns>
    private static bool IsPlatform(AppResponse app, string platform) =>
        string.Equals((app.Platform ?? string.Empty).Trim(), platform, StringComparison.OrdinalIgnoreCase);

    /// <summary>A domain id in the <c>D</c> format.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The text.</returns>
    private static string FormatId(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
}
