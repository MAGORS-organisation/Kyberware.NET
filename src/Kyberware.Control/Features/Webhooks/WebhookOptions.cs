using System.ComponentModel.DataAnnotations;

namespace Kyberware.Control.Features.Webhooks;

/// <summary>
/// Configuration of the webhook module, bound from <c>Kyberware:Webhooks</c>.
/// </summary>
/// <remarks>
/// <para>
/// The retry schedule is the part worth reading twice. A customer endpoint that is down for ten
/// minutes must not lose its deliveries, and a customer endpoint that is down for two days must
/// not be able to hold the queue hostage. Exponential backoff with jitter and a bounded attempt
/// count is how both are true at once; what is left over lands in the dead letter queue, which is
/// visible as <c>kyberware_webhook_dlq_size</c> precisely so that a silent loss becomes a loud one.
/// </para>
/// <para>
/// The tolerance is five minutes. It is published here rather than
/// hidden in the signer because the receiver has to apply the same number: a timestamp older than
/// the tolerance must be refused by the receiver even when the signature verifies, or the
/// signature is a replayable token rather than a proof of freshness.
/// </para>
/// </remarks>
public sealed class WebhookOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Webhooks";

    /// <summary>
    /// How many times one delivery is attempted before it is dead lettered.
    /// </summary>
    [Range(1, 32)]
    public int MaxAttempts { get; set; } = 8;

    /// <summary>Base of the exponential backoff, in seconds.</summary>
    /// <remarks>
    /// Attempt <c>n</c> waits <c>BaseDelaySeconds * 2^(n-1)</c>, capped at
    /// <see cref="MaxDelaySeconds"/> and then spread by jitter. With 8 attempts that is 5 s, 10 s,
    /// 20 s, 40 s, 80 s, 160 s and 320 s (635 s, about 10.6 minutes). Control's
    /// <c>appsettings.json</c> sets the same values; <c>WebhookOptionsTests</c> keeps the two equal.
    /// </remarks>
    [Range(1, 3600)]
    public int BaseDelaySeconds { get; set; } = 5;

    /// <summary>Upper bound of one backoff interval, in seconds.</summary>
    [Range(1, 86400)]
    public int MaxDelaySeconds { get; set; } = 3600;

    /// <summary>
    /// Fraction of the computed delay that is randomised, from 0 to 1.
    /// </summary>
    /// <remarks>
    /// Without jitter, a customer endpoint that fails for every tenant at once gets every retry of
    /// every tenant back at the same instant, which is a self-inflicted thundering herd on an
    /// endpoint that is already struggling.
    /// </remarks>
    [Range(0d, 1d)]
    public double JitterRatio { get; set; } = 0.2d;

    /// <summary>Timeout of one delivery attempt, in seconds.</summary>
    [Range(1, 120)]
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>Timeout for establishing the TCP connection of a delivery, in seconds.</summary>
    [Range(1, 60)]
    public int ConnectTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// How stale a signature may be before a receiver should refuse it, in minutes.
    /// </summary>
    [Range(1, 60)]
    public int SignatureToleranceMinutes { get; set; } = 5;

    /// <summary>How many deliveries one dispatcher pass claims.</summary>
    [Range(1, 1000)]
    public int BatchSize { get; set; } = 50;

    /// <summary>How often the dispatcher looks for due deliveries, in seconds.</summary>
    [Range(1, 3600)]
    public int PollIntervalSeconds { get; set; } = 5;

    /// <summary>Largest number of active subscriptions one tenant may have.</summary>
    /// <remarks>
    /// A soft quota: exceeding it blocks creating another subscription and
    /// never blocks a delivery that already exists.
    /// </remarks>
    [Range(1, 1000)]
    public int MaxSubscriptionsPerTenant { get; set; } = 20;

    /// <summary>Largest number of deliveries a customer may list in one request.</summary>
    [Range(1, 1000)]
    public int MaxDeliveryPageSize { get; set; } = 100;

    /// <summary>
    /// Whether a subscription may point at a host that is not resolvable to a public address.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Off, and it should stay off outside a test harness or a development machine. The checks it
    /// turns off are what stop a webhook from being aimed at <c>169.254.169.254</c> and turning the
    /// control plane into a proxy for the cloud metadata service.
    /// </para>
    /// <para>
    /// On, it also allows plain <c>http</c>, because a loopback listener with a certificate nobody
    /// trusts is not a thing a test can usefully set up. Everything else about a delivery is
    /// unchanged: the payload is the same and the signature is the same.
    /// </para>
    /// </remarks>
    public bool AllowPrivateDestinations { get; set; }

    /// <summary>Backoff before attempt number <paramref name="attempt"/>.</summary>
    /// <param name="attempt">Number of attempts already made, starting at one.</param>
    /// <returns>The un-jittered delay.</returns>
    public TimeSpan DelayFor(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt);

        // Doubling in a long and clamping before the conversion, so a large attempt count cannot
        // overflow into a negative delay and schedule a retry in the past.
        int exponent = Math.Min(attempt - 1, 30);
        long seconds = Math.Min((long)BaseDelaySeconds << exponent, MaxDelaySeconds);

        return TimeSpan.FromSeconds(seconds);
    }
}
