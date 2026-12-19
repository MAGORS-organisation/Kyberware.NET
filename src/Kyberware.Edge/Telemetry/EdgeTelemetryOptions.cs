using System.ComponentModel.DataAnnotations;

namespace Kyberware.Edge.Telemetry;

/// <summary>
/// OpenTelemetry wiring, bound from <c>Kyberware:Telemetry</c>.
/// </summary>
/// <remarks>
/// With no OTLP endpoint configured the pipeline is still built and the instruments still record;
/// nothing is exported. That is intentional: a single-container evaluation deployment has
/// nowhere to export to, and metrics that only exist when a collector happens to be configured are
/// metrics nobody writes an alert against.
/// </remarks>
public sealed class EdgeTelemetryOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Telemetry";

    /// <summary>Value of <c>service.name</c> on every exported signal.</summary>
    [Required(AllowEmptyStrings = false)]
    public string ServiceName { get; set; } = "kyberware-edge";

    /// <summary>Value of <c>service.namespace</c> on every exported signal.</summary>
    [Required(AllowEmptyStrings = false)]
    public string ServiceNamespace { get; set; } = "kyberware";

    /// <summary>
    /// OTLP collector endpoint. Empty disables export and leaves the instruments in place.
    /// </summary>
    public string? OtlpEndpoint { get; set; }

    /// <summary>
    /// Fraction of traces sampled, from 0 to 1.
    /// </summary>
    /// <remarks>
    /// The sampler is parent-based, so a trace started by an SDK and propagated through
    /// <c>traceparent</c> keeps the decision the SDK made and stays joined end to end. This
    /// ratio only applies to traces the edge starts itself.
    /// </remarks>
    [Range(0d, 1d)]
    public double TraceSampleRatio { get; set; } = 0.05d;

    /// <summary>Whether ASP.NET Core and HTTP client instrumentation are added.</summary>
    public bool InstrumentHttp { get; set; } = true;

    /// <summary>Whether .NET runtime instrumentation is added.</summary>
    public bool InstrumentRuntime { get; set; } = true;

    /// <summary>
    /// Whether the native Prometheus <c>GET /metrics</c> scrape endpoint is enabled. Off by default:
    /// the endpoint is anonymous, and an ingress that forwards every path to the edge would publish it.
    /// </summary>
    public bool ExposePrometheusMetrics { get; set; }

    /// <summary>
    /// Bearer token required by <c>GET /metrics</c>. Empty allows unauthenticated scraping when
    /// <see cref="ExposePrometheusMetrics"/> is <see langword="true"/>, which is safe only when no
    /// ingress forwards <c>/metrics</c> to this service.
    /// </summary>
    public string? PrometheusScrapeToken { get; set; }
}
