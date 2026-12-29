using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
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
        "The fingerprint must belong to the app signing key from Play Console (Protected with Play, Play app signing), not to your upload key.";

    /// <summary>Registers an app: <c>POST /api/v1/apps</c> with a fresh idempotency key.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="request">The app to register.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The registered app.</returns>
    /// <exception cref="CliException">
    /// The key may not change apps (<c>AccessDenied.ChangeApps</c>, exit code 4), the workspace does not have one of the
    /// domains (<see cref="NoDomain"/>), or one of them is full (<see cref="DomainFull"/>).
    /// </exception>
    /// <exception cref="KyberwareApiException">
    /// Any other refusal, for example 409 <c>app-taken</c>, which the caller turns into its concrete hint.
    /// </exception>
    public static async Task<AppResponse> RegisterAsync(
        KyberwareApiClient api,
        CreateAppRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            return await api.SendAsync<CreateAppRequest, AppResponse>(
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
        catch (KyberwareApiException ex) when (NoDomain(ex, request.DomainIds) is { } unknown)
        {
            throw unknown;
        }
        catch (KyberwareApiException ex) when (DomainFull(ex) is { } full)
        {
            throw full;
        }
    }

    /// <summary>The failure for a domain id that the workspace does not have.</summary>
    /// <param name="refusal">The refusal of the server. It names the place of the id, for example <c>domain_ids[1]</c>.</param>
    /// <param name="sent">The domain ids sent in <c>domain_ids</c>.</param>
    /// <returns>
    /// The failure for the first such id (<see cref="DomainResolver.NoDomainWithId"/>), or <see langword="null"/> when the
    /// server refused the request for another reason.
    /// </returns>
    public static CliException? NoDomain(KyberwareApiException refusal, IReadOnlyList<Guid> sent)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        ArgumentNullException.ThrowIfNull(sent);

        for (int i = 0; i < sent.Count; i++)
        {
            if (refusal.Problem?.Errors.ContainsKey(string.Create(CultureInfo.InvariantCulture, $"domain_ids[{i}]")) == true)
            {
                return DomainResolver.NoDomainWithId(sent[i], refusal);
            }
        }

        return null;
    }

    /// <summary>The failure for a domain that has as many apps as it can have (409 <c>quota-exceeded</c>).</summary>
    /// <param name="refusal">The refusal of the server. Its detail names the domain and the number.</param>
    /// <returns>The failure, or <see langword="null"/> when the server refused the request for another reason.</returns>
    public static CliException? DomainFull(KyberwareApiException refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        return string.Equals(refusal.Problem?.Type, ProblemCodes.QuotaExceeded, StringComparison.Ordinal)
            ? ProblemTranslator.WithHint(refusal, "`kyberware apps edit <app> --remove-domain <host>` removes a domain from an app.")
            : null;
    }

    /// <summary>
    /// Writes the problems of an app, each as a Warning: every warning the server sent, and for an iOS
    /// app the missing store page (<see cref="AppDisplay.StoreText"/> is <see cref="AppDisplay.Missing"/>).
    /// </summary>
    /// <param name="output">The output.</param>
    /// <param name="app">The app.</param>
    /// <param name="all">Every app of the workspace, for <see cref="AppDisplay.Reference"/>, or <see langword="null"/>.</param>
    public static void WriteProblems(IOutputWriter output, AppResponse app, IReadOnlyList<AppResponse>? all)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(app);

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
