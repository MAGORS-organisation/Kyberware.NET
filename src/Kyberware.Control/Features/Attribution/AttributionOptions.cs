using System.Globalization;

using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// Configuration of the attribution module, bound from <c>Kyberware:Attribution</c>.
/// </summary>
/// <remarks>
/// <para>
/// The strategy order is configuration rather than code because it is a per-deployment product
/// decision: an Android-only customer never wants the claim code prompt, and an iOS-first customer
/// wants it first. The default order is strongest first, and
/// <c>probabilistic</c> is deliberately absent from it. Enabling the probabilistic module is
/// therefore two decisions, not one: it has to be switched on <em>and</em> named in the order.
/// </para>
/// <para>
/// Every window here is short on purpose. Probabilistic accuracy is roughly a
/// coin flip beyond 24 hours, so the 60 minute default is a deliberate departure from the seven day
/// windows commercial vendors quote.
/// </para>
/// </remarks>
public sealed class AttributionOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Attribution";

    /// <summary>
    /// Order applied when <see cref="Strategies"/> is empty: the three deterministic strategies,
    /// strongest first. <c>probabilistic</c> is not part of it.
    /// </summary>
    public static readonly string[] DefaultStrategies =
    [
        AttributionStrategyNames.InstallReferrer,
        AttributionStrategyNames.Login,
        AttributionStrategyNames.ClaimCode,
    ];

    /// <summary>
    /// Strategy names in the order they are tried; the first one that matches wins. Recognised
    /// values are <c>install_referrer</c>, <c>login</c>, <c>claim_code</c> and
    /// <c>probabilistic</c>. An empty list means <see cref="DefaultStrategies"/>.
    /// </summary>
    public IList<string> Strategies { get; } = [];

    /// <summary>Settings of the probabilistic strategy (S4).</summary>
    public ProbabilisticOptions Probabilistic { get; set; } = new();

    /// <summary>Settings of the claim code strategy (S3).</summary>
    public ClaimCodeOptions ClaimCode { get; set; } = new();

    /// <summary>
    /// Half-width, in minutes, of the <c>occurred_at</c> window used to look a click up by its
    /// identifier. The identifier carries its own timestamp, and this window is what lets the
    /// planner prune the partitions of <c>click_events</c>. Widening it costs a partition
    /// per day of width.
    /// </summary>
    public int ClickWindowMinutes { get; set; } = 5;

    /// <summary>
    /// Oldest install referrer that is still honoured, in days. Aligned with the default 30-day
    /// raw click retention (<c>Kyberware:Privacy:Retention:RawDays</c>); operators raising this
    /// toward Play's 90-day limit must raise <c>RawDays</c> to match so raw clicks are not purged first.
    /// </summary>
    public int MaxReferrerAgeDays { get; set; } = 30;

    /// <summary>
    /// How far back login reconciliation looks for a click carrying the same account hash, in
    /// hours.
    /// </summary>
    public int LoginWindowHours { get; set; } = 24;

    /// <summary>Largest request body accepted by the SDK endpoints, in bytes.</summary>
    public int MaxRequestBytes { get; set; } = 128 * 1024;

    /// <summary>Longest accepted installation identifier, in characters: at most <see cref="InstallIdentifier.MaxLength"/>.</summary>
    public int MaxInstallIdLength { get; set; } = 128;

    /// <summary>
    /// Returns the configured strategy order, or the default order when none is configured.
    /// </summary>
    /// <returns>The parsed order. Unknown names have already been rejected at startup by
    /// <see cref="AttributionOptionsValidator"/>, so this method never has to guess.</returns>
    public IReadOnlyList<AttributionStrategy> ResolveOrder()
    {
        IList<string> configured = Strategies.Count == 0 ? DefaultStrategies : Strategies;
        var order = new List<AttributionStrategy>(configured.Count);

        foreach (string name in configured)
        {
            AttributionStrategy strategy = AttributionStrategyNames.Parse(name);

            if (strategy != AttributionStrategy.Unknown && !order.Contains(strategy))
            {
                order.Add(strategy);
            }
        }

        return order;
    }
}

/// <summary>
/// Settings of the probabilistic strategy, bound from <c>Kyberware:Attribution:Probabilistic</c>.
/// </summary>
/// <remarks>
/// Off by default. This is the one strategy that guesses, and it is opt-in for a legal
/// reason (ePrivacy art. 5(3), EDPB Guidelines 2/2023) as much as for a technical one.
/// </remarks>
public sealed class ProbabilisticOptions
{
    /// <summary>Whether the module may run at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Width of the matching window in minutes. Confidence decays linearly to zero across it, and
    /// past its end the answer is <c>none</c> rather than a weak match.
    /// </summary>
    public int WindowMinutes { get; set; } = 60;

    /// <summary>Lowest confidence that is still reported as a match.</summary>
    public decimal MinConfidence { get; set; } = 0.55m;

    /// <summary>
    /// Whether documented attribution consent is required. The engine only accepts
    /// <see langword="true"/>; see <see cref="AttributionOptionsValidator"/> for why.
    /// </summary>
    public bool RequireConsent { get; set; } = true;

    /// <summary>Window as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan Window => TimeSpan.FromMinutes(WindowMinutes);
}

/// <summary>
/// Settings of the claim code strategy, bound from <c>Kyberware:Attribution:ClaimCode</c>.
/// </summary>
public sealed class ClaimCodeOptions
{
    /// <summary>Whether codes may be issued and redeemed.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Time to live of an issued code, in minutes. A six character code carries about 28 bits, so
    /// the short life is not convenience but the control that makes the code safe to use at all.
    /// </summary>
    public int TtlMinutes { get; set; } = 60;

    /// <summary>Time to live as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan Ttl => TimeSpan.FromMinutes(TtlMinutes);
}

/// <summary>
/// Rate limits of the SDK endpoints, bound from <c>Kyberware:RateLimits</c>.
/// </summary>
/// <remarks>
/// The resolve limit looks brutally low until you
/// notice that a correct SDK calls it once in the lifetime of an installation; five per hour is
/// already four retries of headroom.
/// </remarks>
public sealed class AttributionRateLimitOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:RateLimits";

    /// <summary>Permitted <c>POST /v1/resolve</c> calls per installation and window.</summary>
    public int ResolvePermitLimit { get; set; } = 5;

    /// <summary>Width of the resolve window, in minutes.</summary>
    public int ResolveWindowMinutes { get; set; } = 60;

    /// <summary>Bucket size for <c>POST /v1/events</c>: the burst an installation may spend at once.</summary>
    public int EventsBurstLimit { get; set; } = 120;

    /// <summary>Tokens added to the event bucket each replenishment period.</summary>
    public int EventsTokensPerPeriod { get; set; } = 60;

    /// <summary>Replenishment period of the event bucket, in seconds.</summary>
    public int EventsPeriodSeconds { get; set; } = 60;

    /// <summary>
    /// Wrong claim codes one network prefix may present to one tenant per window before further
    /// claim code attempts from it are refused.
    /// </summary>
    /// <remarks>
    /// The per-installation resolve limit is keyed on <c>install_id</c>, which the caller chooses and
    /// can rotate, so it does not bound guessing. This one is keyed on where the guesses come from and
    /// only counts failures, so people who type their code correctly never spend it.
    /// </remarks>
    public int ClaimCodeFailurePermitLimit { get; set; } = 10;

    /// <summary>Width of the wrong claim code window, in seconds.</summary>
    public int ClaimCodeFailureWindowSeconds { get; set; } = 60;

    /// <summary>Claim codes a caller may have issued per window.</summary>
    public int ClaimCodeIssuePermitLimit { get; set; } = 60;

    /// <summary>Width of the claim code issue window, in seconds.</summary>
    public int ClaimCodeIssueWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Bucket size for <c>POST /v1/resolve-link</c>: direct opens one installation may resolve at once.
    /// </summary>
    /// <remarks>
    /// Direct opens get their own bucket. Sharing the resolve limit (five an hour, sized for a call made
    /// once per installation) would refuse the sixth link a user taps within an hour.
    /// </remarks>
    public int LinkResolveBurstLimit { get; set; } = 60;

    /// <summary>Tokens added to the direct-open bucket each replenishment period.</summary>
    public int LinkResolveTokensPerPeriod { get; set; } = 30;

    /// <summary>Replenishment period of the direct-open bucket, in seconds.</summary>
    public int LinkResolvePeriodSeconds { get; set; } = 60;

    /// <summary>
    /// Direct-open lookups per caller network (<c>/24</c> or <c>/48</c>) and minute for a request that
    /// names no installation.
    /// </summary>
    /// <remarks>
    /// An SDK key is publishable, so without an installation the network is the only partition left. This limit bounds only
    /// the calls without an installation. <see cref="LinkResolvePerNetworkPerMinute"/> bounds all calls of a network, and
    /// how many slugs they can test.
    /// </remarks>
    public int LinkResolveAnonymousPerMinute { get; set; } = 30;

    /// <summary>
    /// <c>POST /v1/resolve-link</c> calls one tenant accepts from one caller network (<c>/24</c> or
    /// <c>/48</c>) per minute. <c>0</c> switches the limit off.
    /// </summary>
    /// <remarks>
    /// The bucket of an installation does not bound a client that sends a new <c>install_id</c> with each call. Such a
    /// client can test slugs. So for each <see cref="LinkResolvesPerUnknownSlug"/> calls of the limit, a network can name one
    /// slug that does not exist: 20 slugs per minute, as at the edge node. The same slug counts once. After these, the
    /// network gets no answer until the minute is over. The <c>link_open</c> events of <c>/v1/events</c> count for the same
    /// budget. With <c>0</c>, there is no budget either, and each person who has an SDK key can test any number of slugs.
    /// </remarks>
    public int LinkResolvePerNetworkPerMinute { get; set; } = 600;

    /// <summary>For how many calls of the limit a network can name one slug that does not exist.</summary>
    internal const int LinkResolvesPerUnknownSlug = 30;

    /// <summary>Login-hint registrations permitted per tenant and network prefix in one window.</summary>
    public int LoginHintPermitLimit { get; set; } = 60;

    /// <summary>Width of the login-hint registration window, in seconds.</summary>
    public int LoginHintWindowSeconds { get; set; } = 60;

    /// <summary>
    /// <c>POST /v1/resolve</c> calls one tenant accepts from one caller network (<c>/24</c> or
    /// <c>/48</c>) per minute. <c>0</c> switches the limit off.
    /// </summary>
    /// <remarks>
    /// The per-installation limit is keyed on <c>install_id</c>, which the caller chooses: a client
    /// that sends a fresh one with every call is not bounded by it at all, and each call writes an
    /// installation row. This is the bound on that client. It is sized for carrier-grade NAT, where
    /// one <c>/24</c> carries many real devices, and a correct SDK calls resolve once per installation,
    /// so six hundred a minute from one network is a launch-day peak rather than a normal one.
    /// </remarks>
    public int ResolvePerNetworkPerMinute { get; set; } = 600;

    /// <summary>
    /// Events (not requests) that <c>POST /v1/events</c> accepts for one tenant from one caller
    /// network per minute. <c>0</c> switches the limit off.
    /// </summary>
    /// <remarks>
    /// The same reasoning as <see cref="ResolvePerNetworkPerMinute"/>: the per-installation bucket
    /// does not bound a client that rotates <c>install_id</c>. A full batch must fit, so a non-zero
    /// value may not be smaller than <see cref="EventsBurstLimit"/>.
    /// </remarks>
    public int EventsPerNetworkPerMinute { get; set; } = 6000;
}

/// <summary>
/// Startup validation of <see cref="AttributionOptions"/> and
/// <see cref="AttributionRateLimitOptions"/>.
/// </summary>
/// <remarks>
/// Written by hand rather than with data annotations for the same reason the crypto module does it:
/// the interesting rules are relationships between values, and one of them is a legal rule that
/// deserves to be spelled out where an operator will read it.
/// </remarks>
public sealed class AttributionOptionsValidator
    : IValidateOptions<AttributionOptions>, IValidateOptions<AttributionRateLimitOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, AttributionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        foreach (string strategy in options.Strategies)
        {
            if (AttributionStrategyNames.Parse(strategy) == AttributionStrategy.Unknown)
            {
                failures.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Kyberware:Attribution:Strategies contains '{strategy}', which is not one of " +
                    $"install_referrer, login, claim_code, probabilistic."));
            }
        }

        Range(failures, "Kyberware:Attribution:ClickWindowMinutes", options.ClickWindowMinutes, 1, 1440);
        Range(failures, "Kyberware:Attribution:MaxReferrerAgeDays", options.MaxReferrerAgeDays, 1, 400);
        Range(failures, "Kyberware:Attribution:LoginWindowHours", options.LoginWindowHours, 1, 720);
        Range(failures, "Kyberware:Attribution:MaxRequestBytes", options.MaxRequestBytes, 1024, 4 * 1024 * 1024);
        Range(failures, "Kyberware:Attribution:MaxInstallIdLength", options.MaxInstallIdLength, 8, InstallIdentifier.MaxLength);
        Range(failures, "Kyberware:Attribution:Probabilistic:WindowMinutes", options.Probabilistic.WindowMinutes, 1, 1440);
        Range(failures, "Kyberware:Attribution:ClaimCode:TtlMinutes", options.ClaimCode.TtlMinutes, 1, 1440);

        if (options.Probabilistic.MinConfidence is <= 0m or > 1m)
        {
            failures.Add("Kyberware:Attribution:Probabilistic:MinConfidence must be greater than 0 and at most 1.");
        }

        // The one value the engine refuses to obey. Turning consent off would make the module
        // process device signals without a legal basis under ePrivacy art. 5(3), which EDPB
        // Guidelines 2/2023 confirms covers marketing attribution. Refusing to start is the
        // fail-closed answer; silently ignoring the setting would be worse,
        // because the operator would believe it took effect.
        if (options.Probabilistic is { Enabled: true, RequireConsent: false })
        {
            failures.Add(
                "Kyberware:Attribution:Probabilistic:RequireConsent must stay true while the module is " +
                "enabled. Probabilistic matching processes device signals, for which ePrivacy " +
                "art. 5(3) and EDPB Guidelines 2/2023 require documented consent; this engine " +
                "will not run it without one.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, AttributionRateLimitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        Range(failures, "Kyberware:RateLimits:ResolvePermitLimit", options.ResolvePermitLimit, 1, 10_000);
        Range(failures, "Kyberware:RateLimits:ResolveWindowMinutes", options.ResolveWindowMinutes, 1, 1440);
        Range(failures, "Kyberware:RateLimits:EventsBurstLimit", options.EventsBurstLimit, 1, 100_000);
        Range(failures, "Kyberware:RateLimits:EventsTokensPerPeriod", options.EventsTokensPerPeriod, 1, 100_000);
        Range(failures, "Kyberware:RateLimits:EventsPeriodSeconds", options.EventsPeriodSeconds, 1, 3600);
        Range(failures, "Kyberware:RateLimits:ClaimCodeFailurePermitLimit", options.ClaimCodeFailurePermitLimit, 1, 10_000);
        Range(failures, "Kyberware:RateLimits:ClaimCodeFailureWindowSeconds", options.ClaimCodeFailureWindowSeconds, 1, 3600);
        Range(failures, "Kyberware:RateLimits:ClaimCodeIssuePermitLimit", options.ClaimCodeIssuePermitLimit, 1, 100_000);
        Range(failures, "Kyberware:RateLimits:ClaimCodeIssueWindowSeconds", options.ClaimCodeIssueWindowSeconds, 1, 3600);
        Range(failures, "Kyberware:RateLimits:LinkResolveBurstLimit", options.LinkResolveBurstLimit, 1, 100_000);
        Range(failures, "Kyberware:RateLimits:LinkResolveTokensPerPeriod", options.LinkResolveTokensPerPeriod, 1, 100_000);
        Range(failures, "Kyberware:RateLimits:LinkResolvePeriodSeconds", options.LinkResolvePeriodSeconds, 1, 3600);
        Range(failures, "Kyberware:RateLimits:LinkResolveAnonymousPerMinute", options.LinkResolveAnonymousPerMinute, 1, 100_000);
        Range(failures, "Kyberware:RateLimits:LoginHintPermitLimit", options.LoginHintPermitLimit, 1, 100_000);
        Range(failures, "Kyberware:RateLimits:LoginHintWindowSeconds", options.LoginHintWindowSeconds, 1, 3600);

        Range(failures, "Kyberware:RateLimits:ResolvePerNetworkPerMinute", options.ResolvePerNetworkPerMinute, 0, 1_000_000);
        Range(failures, "Kyberware:RateLimits:EventsPerNetworkPerMinute", options.EventsPerNetworkPerMinute, 0, 10_000_000);
        Range(failures, "Kyberware:RateLimits:LinkResolvePerNetworkPerMinute", options.LinkResolvePerNetworkPerMinute, 0, 1_000_000);

        if (options.EventsTokensPerPeriod > options.EventsBurstLimit)
        {
            failures.Add(
                "Kyberware:RateLimits:EventsTokensPerPeriod must not exceed " +
                "Kyberware:RateLimits:EventsBurstLimit; a bucket cannot hold more than its size.");
        }

        if (options.EventsPerNetworkPerMinute > 0 && options.EventsPerNetworkPerMinute < options.EventsBurstLimit)
        {
            failures.Add(
                "Kyberware:RateLimits:EventsPerNetworkPerMinute must be 0 (off) or at least " +
                "Kyberware:RateLimits:EventsBurstLimit, so that one full batch can be accepted.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static void Range(List<string> failures, string key, int value, int minimum, int maximum)
    {
        if (value < minimum || value > maximum)
        {
            failures.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{key} must be between {minimum} and {maximum}; it is {value}."));
        }
    }
}
