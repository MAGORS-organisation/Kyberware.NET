using Kyberware.Cli.Apps;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Domains;

/// <summary>
/// Prints the result of a domain check as a checklist, one item per check with what to do next, and
/// counts it.
/// </summary>
/// <remarks>
/// The checklist and the propagation notice are for people: in JSON, YAML and CSV the command's
/// document carries the result instead. The notice is about association files reaching devices, so it
/// is left out when the apps are known and none of them is paired with the domain. The hints of the
/// codes are values to act on, so commands in them stay plain, like every checklist detail.
/// </remarks>
internal static class VerificationReport
{
    /// <summary>The path of the Apple app association file on a domain.</summary>
    public const string AppleFilePath = "/.well-known/apple-app-site-association";

    /// <summary>The path of the Android asset links file on a domain.</summary>
    public const string AndroidFilePath = "/.well-known/assetlinks.json";

    /// <summary>The detail label of a hint.</summary>
    private const string NextLabel = "next";

    /// <summary>The most hints one check shows.</summary>
    private const int MaxHints = 3;

    /// <summary>
    /// Prints a verification result: the checklist <c>Checks of &lt;host&gt;</c> with the local check time
    /// as its note, and in the table format the propagation notice as an information line when an app is
    /// paired with the domain or the apps are unknown.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="response">The answer of the check.</param>
    /// <param name="domain">The domain that was checked.</param>
    /// <param name="apps">
    /// The apps of the workspace, to name the Android app in the Play App Signing hint and to tell
    /// whether the propagation notice concerns the domain, or <see langword="null"/> when the key may not
    /// read them (the notice is then printed, since the CLI cannot tell).
    /// </param>
    /// <param name="zone">The zone the check time is shown in.</param>
    /// <returns>The counts of the run; never throws for whatever checks the server sent.</returns>
    public static VerificationSummary Write(
        IOutputWriter output,
        DomainVerificationResponse response,
        DomainResponse domain,
        IReadOnlyList<AppResponse>? apps,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(zone);

        string? androidReference = AndroidAppReference(domain, apps);
        List<ChecklistItem> items = ChecksOf(response).Select(check => Item(check, domain, androidReference)).ToList();
        if (items.Count > 0)
        {
            output.WriteChecklist(
                "Checks of " + domain.Host,
                DisplayFormat.Timestamp(response.CheckedAt, zone),
                items,
                ChecklistLayout.For(items));
        }

        if (output.Format == OutputFormat.Table
            && !string.IsNullOrWhiteSpace(response.PropagationNotice)
            && (apps is null || apps.Any(app => IsPaired(app, domain))))
        {
            output.Info(response.PropagationNotice.Trim());
        }

        return Summarize(response);
    }

    /// <summary>Counts a verification result without printing it.</summary>
    /// <param name="response">The answer of the check.</param>
    /// <returns>
    /// The counts; <see cref="VerificationSummary.Ok"/> when the server reported the run ok and no
    /// check failed.
    /// </returns>
    public static VerificationSummary Summarize(DomainVerificationResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        List<VerificationCheckResult> checks = ChecksOf(response);
        int failed = checks.Count(check => StatusOf(check) == DomainState.Failed);
        int warnings = checks.Count(check => StatusOf(check) == DomainState.Warning);
        return new VerificationSummary(response.Ok && failed == 0, failed, warnings, checks.Count);
    }

    /// <summary>What to do about one code of a check.</summary>
    /// <param name="code">The code, for example <c>well_known.redirect</c>.</param>
    /// <param name="kind">The kind of the check that sent it, for example <c>aasa</c>.</param>
    /// <param name="domain">The domain that was checked.</param>
    /// <param name="androidAppReference">
    /// How to name the first Android app paired with the domain in a command, or <see langword="null"/>
    /// for the placeholder <c>&lt;app&gt;</c>.
    /// </param>
    /// <returns>
    /// The hint, or <see langword="null"/> for a code without one (also <c>dns.txt_mismatch</c>, whose record
    /// is printed instead).
    /// </returns>
    public static string? Hint(string code, string kind, DomainResponse domain, string? androidAppReference)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(domain);

        string host = domain.Host;
        string? path = DomainState.Normalize(kind) switch
        {
            DomainState.AasaKind => AppleFilePath,
            DomainState.AssetlinksKind => AndroidFilePath,
            _ => null,
        };

        switch (DomainState.Normalize(code))
        {
            case "dns.unresolved":
                return "Create a DNS record (A, AAAA or CNAME) for " + host + " that points at your Kyberware edge.";
            case "dns.private_address":
                return "Point " + host + " at a public address of your Kyberware edge; phones cannot reach private addresses.";
            case "dns.internal_name":
                return "Use a public domain name; internal names cannot serve links.";
            case "tls.unreachable":
                return "Make sure https://" + host + " answers with a valid certificate from a public certificate authority.";
            case "well_known.redirect" when path is not null:
                return "Serve " + path + " on " + host + " directly, without a redirect.";
            case "well_known.status" when path is not null:
                return domain.IsActive
                    ? "Make " + path + " on " + host + " answer with status 200; the Kyberware edge serves it when the host points at it."
                    : "The edge serves " + path + " only for active domains. Switch " + host + " on with kyberware domains edit "
                        + host + " --activate.";
            case "well_known.content_type" when path is not null:
                return "Serve " + path + " as application/json.";
            case "well_known.malformed" when path is not null:
                return "Let the Kyberware edge serve " + path + ", or fix its JSON.";
            case "well_known.appid_mismatch" when path == AppleFilePath:
                return "Check the team id and bundle id of your iOS apps: kyberware apps list.";
            case "well_known.appid_mismatch" when path == AndroidFilePath:
                return "Check the SHA-256 fingerprints of your Android apps: kyberware apps list.";
            case "well_known.upload_certificate":
                return "Declare the Play App Signing fingerprint: kyberware apps edit " + (androidAppReference ?? "<app>")
                    + " --play-signing-fingerprints <sha256>.";
            default:
                return null;
        }
    }

    /// <summary>The checklist item of one check.</summary>
    /// <param name="check">The check.</param>
    /// <param name="domain">The domain that was checked.</param>
    /// <param name="androidAppReference">The reference of the Android app for the Play App Signing hint, if known.</param>
    /// <returns>
    /// The item: the mark of the status, the kind name, the server's detail (else the status word) and one
    /// <c>next</c> detail per distinct hint, at most three.
    /// </returns>
    internal static ChecklistItem Item(VerificationCheckResult check, DomainResponse domain, string? androidAppReference)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(domain);

        string kind = check.Kind ?? string.Empty;
        string status = check.Status ?? string.Empty;
        ChecklistMark mark = StatusOf(check) switch
        {
            DomainState.Ok => ChecklistMark.Done,
            DomainState.Warning => ChecklistMark.Attention,
            DomainState.Failed => ChecklistMark.Failed,
            _ => ChecklistMark.Open,
        };
        string text = string.IsNullOrWhiteSpace(check.Detail) ? DomainState.CheckWord(status) : check.Detail.Trim();
        List<(string Label, string Value)> details = (check.Codes ?? [])
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Select(code => Hint(code, kind, domain, androidAppReference))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Take(MaxHints)
            .Select(hint => (Label: NextLabel, Value: hint))
            .ToList();
        return new ChecklistItem(mark, DomainState.KindName(kind), text, details);
    }

    /// <summary>
    /// How the first Android app paired with a domain is named in a command, through
    /// <see cref="AppDisplay.Reference"/>.
    /// </summary>
    /// <param name="domain">The domain.</param>
    /// <param name="apps">The apps of the workspace, or <see langword="null"/> when unknown.</param>
    /// <returns>The reference, or <see langword="null"/> when no Android app is paired with the domain or the apps are unknown.</returns>
    internal static string? AndroidAppReference(DomainResponse domain, IReadOnlyList<AppResponse>? apps)
    {
        ArgumentNullException.ThrowIfNull(domain);

        AppResponse? paired = apps?.FirstOrDefault(app =>
            string.Equals(app.Platform, "android", StringComparison.OrdinalIgnoreCase)
            && IsPaired(app, domain));
        return paired is null ? null : AppDisplay.Reference(paired, apps);
    }

    /// <summary>Whether an app is paired with a domain: its <c>domain_ids</c> contain the domain's id.</summary>
    /// <param name="app">The app.</param>
    /// <param name="domain">The domain.</param>
    /// <returns><see langword="true"/> when the app is paired with the domain.</returns>
    private static bool IsPaired(AppResponse app, DomainResponse domain) => app.DomainIds.Contains(domain.Id);

    /// <summary>The checks of an answer, without entries the server left empty.</summary>
    /// <param name="response">The answer.</param>
    /// <returns>The checks in the server's order.</returns>
    private static List<VerificationCheckResult> ChecksOf(DomainVerificationResponse response) =>
        (response.Checks ?? []).OfType<VerificationCheckResult>().ToList();

    /// <summary>The status of a check, trimmed and lower-case.</summary>
    /// <param name="check">The check.</param>
    /// <returns>The status, empty when the server sent none.</returns>
    private static string StatusOf(VerificationCheckResult check) => DomainState.Normalize(check.Status ?? string.Empty);
}
