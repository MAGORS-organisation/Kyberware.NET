using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;

using Kyberware.Edge.Configuration;
using Kyberware.Edge.Telemetry;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Edge.Clients;

/// <summary>
/// Confirms — or fails to confirm — a user agent's claim to be a crawler, by reverse DNS with forward
/// confirmation.
/// </summary>
/// <remarks>
/// <para>
/// The claim matters because it changes the response. A confirmed crawler is answered with an Open
/// Graph document instead of a redirect and its click is flagged <c>is_bot</c>, which keeps
/// it out of every campaign report. Trusting the user agent alone would therefore hand anyone
/// a free switch for suppressing a competitor's numbers, or for inflating their own by pretending not
/// to be a bot.
/// </para>
/// <para>
/// The protocol is the one Google, Bing and Apple document. Resolve the address to a host name
/// (PTR), require that name to sit under a suffix the operator of the crawler owns, and then resolve
/// that name back to addresses and require the original address to be among them. The second half is
/// what makes it sound: a PTR record is published by whoever controls the address block, so without
/// the forward confirmation anyone could point their own reverse DNS at
/// <c>crawl-66-249-66-1.googlebot.com</c>.
/// </para>
/// <para>
/// Three properties keep two DNS round trips off the critical path. Only a request whose user agent
/// already claims to be a crawler can reach here at all; the verdict is cached per address and
/// crawler for <c>Kyberware:Edge:BotDetection:CacheTtlMinutes</c>; and each request waits under a hard
/// millisecond budget, because an unbounded lookup would turn a slow resolver into a slow redirect.
/// </para>
/// <para>
/// The owner of an address decides how long its reverse lookup takes, and the operating system cannot
/// stop a lookup that has started. So a lookup has a thread of its own and never one of the threads
/// that serve requests, at most <see cref="MaxLookups"/> run at the same time, and an address has one
/// at most. A request without a place does not wait for one. It is not confirmed, and neither is a
/// request whose budget ends. Only the result of a lookup is remembered, also when it comes too late
/// for the request that started it.
/// </para>
/// <para>
/// Crawlers that publish no reverse DNS convention — the social preview fetchers — are reported as
/// genuine rather than as forgeries. That is the bounded acceptance
/// <see cref="CrawlerCatalog"/> documents: confirming them would need their published address ranges,
/// downloading those would be an outbound third-party call the resolve path never makes, and the worst a forged
/// <c>facebookexternalhit</c> obtains is the Open Graph document the link already publishes to anyone
/// it is shared with. It obtains even that only where the link's rules would send a visitor somewhere:
/// the resolver evaluates the rules first, and a blocking rule answers a crawler with the same page as
/// anybody else. Marking them unverified instead would withhold exactly that
/// document from link previews.
/// </para>
/// </remarks>
public sealed class BotVerifier : IBotVerifier
{
    /// <summary>
    /// How long a failed verification is remembered, as a fraction of the configured TTL.
    /// </summary>
    /// <remarks>
    /// A negative verdict is cached for a fifth of the positive one. A resolver outage otherwise pins
    /// every genuine crawler into the "spoofed" bucket for a full hour, which would silently empty
    /// every link preview on the internet for that long.
    /// </remarks>
    private const int NegativeTtlDivisor = 5;

    /// <summary>How many lookups run at the same time in this process.</summary>
    internal const int MaxLookups = 8;

    private readonly BotDetectionOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BotVerifier> _logger;
    private readonly Func<string, string?> _hostNameOf;
    private readonly Func<string, IPAddress[]> _addressesOf;
    private readonly ConcurrentDictionary<Key, Verdict> _cache = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Lookup> _lookups = new(MaxLookups, StringComparer.Ordinal);

    /// <summary>Creates the verifier.</summary>
    /// <param name="options">Bot detection options.</param>
    /// <param name="timeProvider">Clock used for cache expiry.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public BotVerifier(
        IOptions<BotDetectionOptions> options,
        TimeProvider timeProvider,
        ILogger<BotVerifier> logger)
        : this(options, timeProvider, logger, static address => Dns.GetHostEntry(address).HostName, Dns.GetHostAddresses)
    {
    }

    /// <summary>Creates the verifier over a DNS that the caller controls.</summary>
    /// <param name="options">Bot detection options.</param>
    /// <param name="timeProvider">Clock used for cache expiry and for the budget.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="hostNameOf">Finds the host name of an address, and blocks until it is known.</param>
    /// <param name="addressesOf">Finds the addresses of a host name, and blocks until they are known.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    internal BotVerifier(
        IOptions<BotDetectionOptions> options,
        TimeProvider timeProvider,
        ILogger<BotVerifier> logger,
        Func<string, string?> hostNameOf,
        Func<string, IPAddress[]> addressesOf)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _hostNameOf = hostNameOf;
        _addressesOf = addressesOf;
    }

    /// <summary>How many lookups run at this moment, for diagnostics.</summary>
    internal int RunningLookups
    {
        get
        {
            lock (_gate)
            {
                return _lookups.Count;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> IsGenuineAsync(string crawlerName, IPAddress? address, CancellationToken ct)
    {
        // Not a crawler this build knows about. Nothing to confirm, so nothing is confirmed.
        if (!CrawlerCatalog.TryGetVerificationSuffixes(crawlerName, out string[] suffixes))
        {
            return false;
        }

        // Recognised but not confirmable by DNS: see the remarks on this type.
        if (suffixes.Length == 0)
        {
            return true;
        }

        if (!_options.ReverseDnsVerify)
        {
            return true;
        }

        if (address is null)
        {
            return false;
        }

        IPAddress normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var key = new Key(crawlerName, normalized.ToString());
        DateTimeOffset now = _timeProvider.GetUtcNow();

        if (_cache.TryGetValue(key, out Verdict cached) && cached.ExpiresAt > now)
        {
            return cached.IsGenuine;
        }

        if (FindOrStart(key, normalized, suffixes) is not { } lookup)
        {
            return false;
        }

        try
        {
            return await lookup.WaitAsync(TimeSpan.FromMilliseconds(_options.VerificationTimeoutMilliseconds), _timeProvider, ct);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            EdgeLog.BotVerificationFailed(_logger, crawlerName, exception);
            return false;
        }
    }

    /// <summary>
    /// Returns the lookup that runs for this claim, or starts one.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when no place is free, or when the lookup of the address is for the name of another crawler.
    /// </returns>
    private Task<bool>? FindOrStart(Key key, IPAddress address, string[] suffixes)
    {
        lock (_gate)
        {
            if (_lookups.TryGetValue(key.Address, out Lookup running))
            {
                return running.CrawlerName == key.CrawlerName ? running.Result : null;
            }

            if (_lookups.Count >= MaxLookups)
            {
                return null;
            }

            Task<bool> result = Task.Factory.StartNew(
                () => Run(key, address, suffixes),
                CancellationToken.None,
                TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
                TaskScheduler.Default);
            _lookups.Add(key.Address, new Lookup(key.CrawlerName, result));

            return result;
        }
    }

    /// <summary>Does one lookup, remembers its verdict, and then frees its place.</summary>
    private bool Run(Key key, IPAddress address, string[] suffixes)
    {
        try
        {
            bool genuine = Confirm(key, address, suffixes);
            Store(key, genuine, _timeProvider.GetUtcNow());

            return genuine;
        }
        finally
        {
            lock (_gate)
            {
                _ = _lookups.Remove(key.Address);
            }
        }
    }

    /// <summary>
    /// Runs the reverse lookup and the forward confirmation.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A DNS failure of any kind must not fail the request. Every failure is logged and the branch " +
                        "returns false, which is the deny-by-default outcome.")]
    private bool Confirm(Key key, IPAddress address, string[] suffixes)
    {
        try
        {
            string? hostName = _hostNameOf(key.Address);

            if (string.IsNullOrEmpty(hostName) || !MatchesSuffix(hostName, suffixes))
            {
                return false;
            }

            foreach (IPAddress candidate in _addressesOf(hostName))
            {
                if (candidate.Equals(address))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception exception)
        {
            EdgeLog.BotVerificationFailed(_logger, key.CrawlerName, exception);
            return false;
        }
    }

    /// <summary>
    /// Whether a reverse-resolved host name sits under one of the crawler operator's suffixes.
    /// </summary>
    /// <remarks>
    /// The comparison is anchored at a label boundary, which the leading dot in every catalogue entry
    /// supplies: without it <c>evil-googlebot.com</c> and <c>notgoogle.com</c> would both pass. The
    /// trailing dot of a fully qualified name is stripped first, because a resolver may or may not
    /// return it and a suffix never carries one.
    /// </remarks>
    private static bool MatchesSuffix(string hostName, string[] suffixes)
    {
        ReadOnlySpan<char> name = hostName.AsSpan().TrimEnd('.');

        foreach (string suffix in suffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Records a verdict, keeping the cache bounded.</summary>
    /// <remarks>
    /// The key space is attacker controlled — a client picks its own source address within whatever
    /// range it has — so the dictionary is capacity bounded. The reset is generational for the same
    /// reason it is in <see cref="ClientClassifier"/>: least-recently-used bookkeeping would cost more
    /// than the two DNS lookups it saves, and a flood should degrade to no caching rather than to
    /// unbounded memory.
    /// </remarks>
    private void Store(Key key, bool genuine, DateTimeOffset now)
    {
        int minutes = genuine
            ? _options.CacheTtlMinutes
            : Math.Max(1, _options.CacheTtlMinutes / NegativeTtlDivisor);

        if (_cache.Count >= _options.CacheCapacity)
        {
            _cache.Clear();
        }

        _cache[key] = new Verdict(genuine, now.AddMinutes(minutes));
    }

    /// <summary>Cache key: one crawler claim from one address.</summary>
    private readonly record struct Key(string CrawlerName, string Address);

    /// <summary>A cached verification result and the instant it stops being trusted.</summary>
    private readonly record struct Verdict(bool IsGenuine, DateTimeOffset ExpiresAt);

    /// <summary>A lookup that runs, and for which crawler.</summary>
    private readonly record struct Lookup(string CrawlerName, Task<bool> Result);
}
