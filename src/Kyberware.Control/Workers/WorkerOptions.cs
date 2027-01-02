using System.ComponentModel.DataAnnotations;

namespace Kyberware.Control.Workers;

/// <summary>
/// Configuration of the background workers, bound from <c>Kyberware:Workers</c>.
/// </summary>
/// <remarks>
/// <para>
/// Every worker can be switched off individually, and that is not a convenience. A deployment that
/// splits the control plane into an API tier and a jobs tier runs the same image twice with
/// different switches; a deployment doing a delicate migration turns the retention job off for a
/// week; a development machine turns everything off so that starting the API does not start
/// reaching out to the internet. The alternative — a single "run workers" flag — forces all of
/// those into all-or-nothing.
/// </para>
/// <para>
/// The intervals are deliberately coarse. None of these jobs is latency sensitive: the nightly
/// checks run once a day, the rollup follows the click stream by minutes
/// because the watermark already refuses to aggregate a bucket that is still filling, and the
/// dispatcher polls in seconds because a webhook that arrives a minute late is a webhook a customer
/// notices.
/// </para>
/// </remarks>
public sealed class WorkerOptions : IValidatableObject
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Workers";

    /// <summary>
    /// Master switch. With this off no worker is registered at all, which is what an API-only
    /// replica wants.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Longest a worker waits to take the leader lock before giving up for this tick, in seconds.
    /// </summary>
    /// <remarks>
    /// The lock is taken with <c>pg_try_advisory_lock</c>, which never blocks, so this bounds only
    /// the connection and the round trip. A worker that cannot reach the database simply does not
    /// run, and says so.
    /// </remarks>
    [Range(1, 120)]
    public int LockTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Random delay, in seconds, added before a worker's first tick.
    /// </summary>
    /// <remarks>
    /// Replicas start together — a rolling deploy finishes within seconds — so without jitter every
    /// replica contends for every lock at the same instant, and every job's first pass is a
    /// thundering herd against the same rows.
    /// </remarks>
    [Range(0, 600)]
    public int StartupJitterSeconds { get; set; } = 30;

    /// <summary>Nightly verification of the customers' association files.</summary>
    public DomainVerificationWorkerOptions DomainVerification { get; set; } = new();

    /// <summary>Periodic aggregation into the reporting tables.</summary>
    public ScheduledWorkerOptions Rollup { get; set; } = new() { IntervalMinutes = 5 };

    /// <summary>Retention and anonymisation of the click stream.</summary>
    public ScheduledWorkerOptions Retention { get; set; } = new() { IntervalMinutes = 6 * 60 };

    /// <summary>Draining, signing and delivering the webhook outbox.</summary>
    public ScheduledWorkerOptions WebhookDispatch { get; set; } = new() { IntervalMinutes = 0 };

    /// <summary>Replacement of the webhook signing key (<c>Kyberware:Crypto:KeyRotationDays</c>).</summary>
    public ScheduledWorkerOptions KeyRotation { get; set; } = new() { IntervalMinutes = 60 };

    /// <summary>Nightly re-check of the targets of active links.</summary>
    public UrlReputationWorkerOptions UrlReputation { get; set; } = new();

    /// <summary>Refresh of the GeoIP database that the edge node reads (<c>Kyberware:Edge:GeoIp</c>).</summary>
    public GeoIpUpdateWorkerOptions GeoIpUpdate { get; set; } = new();

    /// <inheritdoc />
    /// <remarks>
    /// The ranges above do not include the settings of a single worker. The GeoIP refresh is checked here,
    /// because a mistake in it stays unnoticed for weeks: the edge node continues with old data. A mistake
    /// does not matter while the refresh does not run.
    /// </remarks>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        Enabled && GeoIpUpdate.Enabled ? GeoIpUpdate.FindMistakes() : [];
}

/// <summary>Settings shared by every scheduled worker.</summary>
public class ScheduledWorkerOptions
{
    /// <summary>Whether this worker runs.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Interval between passes, in minutes. For two workers, zero means "use the module's own interval":
    /// the webhook dispatcher then follows <c>Kyberware:Webhooks:PollIntervalSeconds</c>, and the re-check
    /// of link targets follows <c>Kyberware:Abuse:RecheckIntervalHours</c>, instead of carrying a second
    /// number that can disagree with it. For the other workers, zero means one minute.
    /// </summary>
    [Range(0, 43200)]
    public int IntervalMinutes { get; set; } = 60;

    /// <summary>
    /// Whether the first pass runs at startup, as soon as the database is ready, rather than after the first interval.
    /// </summary>
    public bool RunAtStartup { get; set; } = true;
}

/// <summary>Settings of the nightly domain verification worker.</summary>
public sealed class DomainVerificationWorkerOptions : ScheduledWorkerOptions
{
    /// <summary>Creates the options with a nightly default.</summary>
    public DomainVerificationWorkerOptions()
    {
        IntervalMinutes = 24 * 60;
        RunAtStartup = false;
    }

    /// <summary>Timeout of one association file fetch, in seconds.</summary>
    [Range(1, 120)]
    public int FetchTimeoutSeconds { get; set; } = 10;

    /// <summary>Largest association file that is read, in bytes.</summary>
    [Range(1024, 4 * 1024 * 1024)]
    public int MaxDocumentBytes { get; set; } = 256 * 1024;

    /// <summary>How many domains are verified in one pass.</summary>
    [Range(1, 100_000)]
    public int MaxDomainsPerRun { get; set; } = 1_000;

    /// <summary>
    /// Whether an unresolvable host is treated as a possible subdomain takeover.
    /// </summary>
    /// <remarks>
    /// On. A host that stops resolving is the visible signature of a dangling CNAME: the record
    /// still points at a provider, the resource behind it is gone, and anybody who claims that name
    /// at the provider inherits the domain — association files, deep links and all. It is reported
    /// as a failed <c>dns</c> check rather than as a transient error, because treating it as
    /// transient is how a takeover goes unnoticed for a month.
    /// </remarks>
    public bool ReportUnresolvableAsTakeoverRisk { get; set; } = true;
}

/// <summary>Settings of the nightly URL reputation re-check.</summary>
public sealed class UrlReputationWorkerOptions : ScheduledWorkerOptions
{
    /// <summary>
    /// Creates the options. The interval is that of <c>Kyberware:Abuse:RecheckIntervalHours</c>, nightly by default.
    /// </summary>
    public UrlReputationWorkerOptions()
    {
        IntervalMinutes = 0;
        RunAtStartup = false;
    }

    /// <summary>How many links are re-checked in one pass.</summary>
    /// <remarks>
    /// A bound rather than a target. The pass walks active links oldest-checked first, so a large
    /// instance simply takes several nights to come round — which is fine, and far better than one
    /// pass that holds a connection for an hour.
    /// </remarks>
    [Range(1, 1_000_000)]
    public int MaxLinksPerRun { get; set; } = 2_000;

    /// <summary>How many applications with a store URL are re-checked in one pass, in addition to the links.</summary>
    [Range(1, 1_000_000)]
    public int MaxAppsPerRun { get; set; } = 500;

    /// <summary>How many links or applications are checked concurrently.</summary>
    [Range(1, 64)]
    public int Concurrency { get; set; } = 4;
}

/// <summary>Settings of the GeoIP database refresh.</summary>
/// <remarks>
/// Disabled, because the database this fetches is licensed and the licence is the deployment's, not the
/// engine's. MaxMind requires an account and a licence key for GeoLite; an air-gapped or licence-averse
/// deployment ships the file by other means and leaves this off, which is why the edge treats a missing
/// database as "no geography" rather than as an error.
/// </remarks>
public sealed class GeoIpUpdateWorkerOptions : ScheduledWorkerOptions
{
    /// <summary>
    /// Longest time between two passes, in minutes. A pass looks at the age of the file first, so most
    /// passes do nothing, and a download that failed is tried again on the same day, not after a week.
    /// </summary>
    private const int MaxPassMinutes = 6 * 60;

    /// <summary>Creates the options with a weekly default.</summary>
    /// <remarks>
    /// <see cref="ScheduledWorkerOptions.IntervalMinutes"/> is the age at which the installed database is
    /// downloaded again. A pass at start-up is therefore cheap: it downloads only a database that is
    /// missing or due.
    /// </remarks>
    public GeoIpUpdateWorkerOptions()
    {
        Enabled = false;
        IntervalMinutes = 7 * 24 * 60;
    }

    /// <summary>
    /// The <c>https</c> URL of the database: a <c>.tar.gz</c> file as MaxMind serves it, a
    /// <c>.mmdb.gz</c> file or a <c>.mmdb</c> file.
    /// </summary>
    public string? DownloadUrl { get; set; }

    /// <summary>
    /// The <c>https</c> URL of a file that starts with the SHA-256 of the download. Empty means that the
    /// source has no such file, and the download is then checked for its size and its format only.
    /// </summary>
    public string? ChecksumUrl { get; set; }

    /// <summary>Account ID for a source that needs a sign-in (HTTP Basic, the user name).</summary>
    public string? AccountId { get; set; }

    /// <summary>Licence key that belongs to <see cref="AccountId"/> (HTTP Basic, the password).</summary>
    /// <remarks>It goes only to the server that the URL names, never to another one that a redirect names.</remarks>
    public string? LicenseKey { get; set; }

    /// <summary>
    /// Whether the source may be a server in the operator's own network. Also permits <c>http</c>.
    /// </summary>
    /// <remarks>
    /// Off, so that a redirect of the source cannot make the control plane call an internal address or
    /// the metadata service of a cloud provider.
    /// </remarks>
    public bool AllowPrivateSource { get; set; }

    /// <summary>Path of the database file that the edge reads, the same file as <c>Kyberware:Edge:GeoIp:Path</c>.</summary>
    public string? DatabasePath { get; set; }

    /// <summary>Limit of one refresh from the first request to the installed file, in seconds.</summary>
    [Range(1, 3600)]
    public int TimeoutSeconds { get; set; } = 600;

    /// <summary>Largest download, and largest content of a download that has to be unpacked, in bytes.</summary>
    [Range(1024, 1024L * 1024 * 1024)]
    public long MaxDownloadBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>Age at which the installed database is downloaded again.</summary>
    internal TimeSpan Interval => TimeSpan.FromMinutes(Math.Max(IntervalMinutes, 1));

    /// <summary>
    /// Time between two passes: not more than <see cref="MaxPassMinutes"/>, and a whole part of
    /// <see cref="Interval"/>, so that one of the passes comes at the interval itself.
    /// </summary>
    internal TimeSpan PassInterval => Interval / Math.Ceiling(Interval.TotalMinutes / MaxPassMinutes);

    /// <summary>Finds the settings with which a refresh cannot work.</summary>
    /// <returns>One result for each mistake. It has the full key and never the licence key.</returns>
    internal IEnumerable<ValidationResult> FindMistakes()
    {
        const string Section = WorkerOptions.SectionName + ":GeoIpUpdate:";

        List<ValidationResult> ranges = [];
        _ = Validator.TryValidateObject(this, new ValidationContext(this), ranges, validateAllProperties: true);

        foreach (ValidationResult range in ranges)
        {
            string name = range.MemberNames.First();

            yield return new ValidationResult($"{Section}{name}: {range.ErrorMessage}", [name]);
        }

        if (!IsPermittedSource(DownloadUrl, AllowPrivateSource))
        {
            yield return new ValidationResult(
                Section + "DownloadUrl must be an https URL without a user name (http only with AllowPrivateSource).",
                [nameof(DownloadUrl)]);
        }

        if (!string.IsNullOrWhiteSpace(ChecksumUrl) && !IsPermittedSource(ChecksumUrl, AllowPrivateSource))
        {
            yield return new ValidationResult(
                Section + "ChecksumUrl must be empty or an https URL without a user name (http only with AllowPrivateSource).",
                [nameof(ChecksumUrl)]);
        }

        if (string.IsNullOrWhiteSpace(AccountId) != string.IsNullOrWhiteSpace(LicenseKey))
        {
            yield return new ValidationResult(
                Section + "AccountId and LicenseKey belong together: set both or none.",
                [nameof(AccountId), nameof(LicenseKey)]);
        }

        if (string.IsNullOrWhiteSpace(DatabasePath)
            || !Path.IsPathFullyQualified(DatabasePath)
            || Path.GetFileName(DatabasePath).Length == 0)
        {
            yield return new ValidationResult(
                Section + "DatabasePath must be the absolute path of the file that the edge node reads (Kyberware:Edge:GeoIp:Path).",
                [nameof(DatabasePath)]);
        }
    }

    /// <summary>Whether the control plane may ask this address for the database.</summary>
    internal static bool IsPermittedSource(Uri address, bool allowPrivateSource) =>
        (address.Scheme == Uri.UriSchemeHttps || (allowPrivateSource && address.Scheme == Uri.UriSchemeHttp))
        && address.UserInfo.Length == 0;

    private static bool IsPermittedSource(string? address, bool allowPrivateSource) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? parsed) && IsPermittedSource(parsed, allowPrivateSource);
}
