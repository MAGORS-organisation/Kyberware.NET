using System.Text.Json.Serialization;

using Kyberware.Domain.Contracts;

namespace Kyberware.Control.Features.Webhooks;

/// <summary>
/// Source generated serialization metadata for the webhook envelope and the module's API surface.
/// </summary>
/// <remarks>
/// <para>
/// The options mirror <c>KyberwareJson.Default</c>, so a payload produced here is spelled exactly like
/// every other Kyberware payload: snake_case members, string enumerations, null members omitted.
/// </para>
/// <para>
/// A source generated context rather than reflection, for a reason that goes beyond the shared
/// kernel's general rule: the bytes this produces are the bytes that get signed and sent, and a
/// retry has to reproduce them exactly. Deterministic, generated writing is what makes that
/// dependable — and it keeps the assembly trimmable, which a control plane inherits from the same
/// discipline the edge is held to.
/// </para>
/// <para>
/// The answers of the routes that change or send something are here too. The lists and the request body use the JSON
/// options of the host, as each other route of the management API does.
/// </para>
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(WebhookPayload))]
[JsonSerializable(typeof(WebhookCreatedResponse))]
[JsonSerializable(typeof(WebhookDeliveryReplayResponse))]
[JsonSerializable(typeof(TestWebhookResponse))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public sealed partial class WebhookJsonContext : JsonSerializerContext;
