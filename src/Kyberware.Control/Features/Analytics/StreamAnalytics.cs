using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Kyberware.Analytics.Postgres;
using Kyberware.Control.Identity;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Ports;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Analytics;

/// <summary>
/// <c>GET /api/v1/analytics/stream</c> — a live view of the current bucket over Server-Sent Events.
/// </summary>
/// <remarks>
/// <para>
/// A nice-to-have, implemented honestly rather than impressively. The click stream is
/// written by the <em>edge</em> process, not by the control plane, so there is no in-process event
/// the control plane could forward; a genuinely push-based stream would need the edge to publish to
/// a bus and would put a second piece of infrastructure into a design whose whole premise is that a
/// self-hoster needs only PostgreSQL. What this endpoint does instead is poll the
/// analytics store on an interval the client chooses within bounds, and emit a snapshot whenever it
/// changes. For a dashboard tile that is indistinguishable from a push; for anything that needs
/// millisecond latency it is the wrong tool, and it says so here rather than in a support ticket.
/// </para>
/// <para>
/// <b>The seam, if push is wanted later.</b> Replace <see cref="PollAsync"/> with a subscription:
/// the edge already writes through <c>IClickEventSink</c>, so a deployment that adds a bus
/// publishes there and this method consumes from it. Nothing else in this file, and nothing in the
/// endpoint registration, has to change — the shape is already an
/// <see cref="IAsyncEnumerable{T}"/> of snapshots.
/// </para>
/// <para>
/// Payloads are pre-serialized through the module's source generated context and emitted as
/// strings, so no reflection based serializer touches a connection that stays open for hours.
/// </para>
/// </remarks>
public static class StreamAnalytics
{
    /// <summary>Shortest polling interval a client may ask for, in seconds.</summary>
    public const int MinIntervalSeconds = 2;

    /// <summary>Longest polling interval a client may ask for, in seconds.</summary>
    public const int MaxIntervalSeconds = 60;

    /// <summary>Default polling interval, in seconds.</summary>
    public const int DefaultIntervalSeconds = 10;

    /// <summary>Event name of a snapshot of the current bucket.</summary>
    public const string SnapshotEvent = "snapshot";

    /// <summary>Event name of a keep-alive sent when nothing changed.</summary>
    public const string HeartbeatEvent = "heartbeat";

    /// <summary>Maximum concurrent SSE analytics streams allowed per tenant.</summary>
    public const int MaxConcurrentStreamsPerTenant = 10;

    /// <summary>Maximum duration of a single SSE analytics stream before the client reconnects.</summary>
    public static readonly TimeSpan MaxStreamDuration = TimeSpan.FromMinutes(30);

    private static readonly Lock ActiveStreamsGate = new();
    private static readonly Dictionary<Guid, int> ActiveStreamsByTenant = [];

    /// <summary>
    /// A live view of the window over Server-Sent Events.
    /// </summary>
    /// <param name="report">The period and the filters. Without an end, the period moves with the clock.</param>
    /// <param name="intervalSeconds">How often the server counts again, in seconds.</param>
    /// <param name="context">The request.</param>
    /// <param name="store">The analytics store.</param>
    /// <param name="gate">Limits how many queries run at the same time.</param>
    /// <param name="credentials">Says if the credential of the request is still valid.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <returns>The event stream, or a problem document when the query is not valid.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "StreamLease ownership transfers to HttpResponse.RegisterForDispose and PollAsync's finally block.")]
    public static IResult Handle(
        [AsParameters] ReportQuery report,
        [FromQuery(Name = "interval_seconds"), Range(MinIntervalSeconds, MaxIntervalSeconds), DefaultValue(DefaultIntervalSeconds)] int? intervalSeconds,
        HttpContext context,
        IClickAnalyticsStore store,
        AnalyticsGate gate,
        LiveCredential credentials,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(timeProvider);

        AnalyticsQueryBinding binding = AnalyticsQueryBinder.Bind(report, context, timeProvider);

        if (binding.Query is not { } query)
        {
            return binding.Problem!;
        }

        if (TryAcquireStreamSlot(query.TenantId) is not { } lease)
        {
            return Kyberware.Control.Infrastructure.KyberwareProblem.Create(
                StatusCodes.Status429TooManyRequests,
                ProblemCodes.TooManyStreams,
                "Too Many Concurrent Streams",
                $"A tenant may open at most {MaxConcurrentStreamsPerTenant} concurrent analytics streams.");
        }

        context.Response.RegisterForDispose(lease);

        TimeSpan interval = TimeSpan.FromSeconds(intervalSeconds ?? DefaultIntervalSeconds);

        // Without an explicit end the window is "until now", and now moves. The binder resolved it to
        // one instant at connect; holding on to that would keep asking for the same closed window, so
        // a live view would show its first snapshot and then heartbeats for ever.
        bool follow = report.To is null;

        return TypedResults.ServerSentEvents(
            PollAsync(query, follow, CountAsync, timeProvider, interval, lease, context.RequestAborted));

        // A stream lives longer than the check of its request, so each poll repeats this check. It holds its place only
        // during the check and the query, and not while the client reads the event.
        async Task<FunnelSummary?> CountAsync(Func<AnalyticsQuery> next, CancellationToken cancellationToken)
        {
            using IDisposable place = await gate.EnterPollAsync(query.TenantId, cancellationToken);

            return await credentials.IsValidAsync(context, cancellationToken)
                ? await store.GetFunnelAsync(next(), cancellationToken)
                : null;
        }
    }

    /// <summary>
    /// Polls the store and yields a snapshot whenever the numbers move.
    /// </summary>
    /// <param name="query">The bound, tenant scoped query.</param>
    /// <param name="follow">Whether the window keeps its width and moves with the clock, which is
    /// the case when the caller named no end.</param>
    /// <param name="count">Counts once. It asks for the query when it can start, and gives nothing when the credential is not
    /// valid anymore. The stream then ends.</param>
    /// <param name="timeProvider">Clock, also driving the timer so a test can advance it.</param>
    /// <param name="interval">The time from the end of a poll to the next one.</param>
    /// <param name="lease">Per-tenant concurrent stream lease released on stream completion.</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects.</param>
    /// <returns>The stream of events.</returns>
    /// <remarks>
    /// A heartbeat is emitted when nothing changed, for the unglamorous reason that a proxy will
    /// close an idle connection and a dashboard will then show stale numbers with no error.
    /// </remarks>
    internal static async IAsyncEnumerable<SseItem<string>> PollAsync(
        AnalyticsQuery query,
        bool follow,
        Func<Func<AnalyticsQuery>, CancellationToken, Task<FunnelSummary?>> count,
        TimeProvider timeProvider,
        TimeSpan interval,
        IDisposable lease,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            string? previous = null;
            TimeSpan width = query.To - query.From;
            DateTimeOffset deadline = timeProvider.GetUtcNow().Add(MaxStreamDuration);

            while (!cancellationToken.IsCancellationRequested && timeProvider.GetUtcNow() < deadline)
            {
                FunnelSummary? summary = null;

                try
                {
                    summary = await count(Next, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // The client went away. Ending the enumeration is the whole of the cleanup.
                    yield break;
                }

                if (summary is null)
                {
                    yield break;
                }

                string payload = JsonSerializer.Serialize(summary, AnalyticsJsonContext.Default.FunnelSummary);

                if (!string.Equals(payload, previous, StringComparison.Ordinal))
                {
                    previous = payload;
                    yield return new SseItem<string>(payload, SnapshotEvent);
                }
                else
                {
                    // Ordinal equality on the rendered bytes rather than a field-by-field comparison:
                    // the payload is what the client receives, so it is the right thing to compare.
                    yield return new SseItem<string>(string.Empty, HeartbeatEvent);
                }

                if (timeProvider.GetUtcNow() >= deadline)
                {
                    yield break;
                }

                try
                {
                    await Task.Delay(interval, timeProvider, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    yield break;
                }
            }

            AnalyticsQuery Next()
            {
                DateTimeOffset now = timeProvider.GetUtcNow();

                return follow ? query with { From = now - width, To = now } : query;
            }
        }
        finally
        {
            lease.Dispose();
        }
    }

    internal static StreamLease? TryAcquireStreamSlot(Guid tenantId)
    {
        lock (ActiveStreamsGate)
        {
            int active = ActiveStreamsByTenant.GetValueOrDefault(tenantId);

            if (active >= MaxConcurrentStreamsPerTenant)
            {
                return null;
            }

            ActiveStreamsByTenant[tenantId] = active + 1;
            return new StreamLease(tenantId);
        }
    }

    private static void ReleaseStreamSlot(Guid tenantId)
    {
        lock (ActiveStreamsGate)
        {
            if (!ActiveStreamsByTenant.TryGetValue(tenantId, out int active))
            {
                return;
            }

            if (active <= 1)
            {
                _ = ActiveStreamsByTenant.Remove(tenantId);
            }
            else
            {
                ActiveStreamsByTenant[tenantId] = active - 1;
            }
        }
    }

    internal sealed class StreamLease(Guid tenantId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                ReleaseStreamSlot(tenantId);
            }
        }
    }
}
