using System.Text.Json.Nodes;

using Microsoft.OpenApi;

namespace Kyberware.Control.Infrastructure;

/// <summary>The members of a problem document that RFC 9457 does not define.</summary>
/// <remarks>The code uses these names, and the OpenAPI document reads them from here. So it has each of them.</remarks>
internal static class ProblemMembers
{
    internal const string TraceId = "trace_id";
    internal const string Errors = "errors";
    internal const string Reason = "reason";
    internal const string CanReissue = "can_reissue";
    internal const string IssuedId = "issued_id";
    internal const string IssuedPrefix = "issued_prefix";
    internal const string OwnershipTxtHost = "ownership_txt_host";
    internal const string OwnershipTxtValue = "ownership_txt_value";

    /// <summary>The members with their schemas.</summary>
    internal static IEnumerable<(string Member, OpenApiSchema Schema)> Schemas() =>
    [
        (TraceId, Text("The identifier of the request in the log of the control plane. Each problem has it.")),
        (Errors, new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = "What is wrong, for each member or parameter that is not valid. The key `body` is about the body as a whole.",
            AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.Array, Items = new OpenApiSchema { Type = JsonSchemaType.String } },
        }),
        (Reason, Text("The cause, when one problem type has several.", ProblemReasons.All)),
        (CanReissue, new OpenApiSchema { Type = JsonSchemaType.Boolean, Description = "`claim-code-invalid`: whether a new claim code can be successful." }),
        (IssuedId, Text("`one_time_secret`: the identifier of the key that the first request made.")),
        (IssuedPrefix, Text("`one_time_secret`: the prefix of this key.")),
        (OwnershipTxtHost, Text("`domain-taken`: the name of the DNS TXT record that proves that the host is yours. Absent when no record can prove it.")),
        (OwnershipTxtValue, Text("`domain-taken`: the value of this record.")),
    ];

    private static OpenApiSchema Text(string description, params string[] values) => new()
    {
        Type = JsonSchemaType.String,
        Description = description,
        Examples = values.Length == 0 ? null : [.. values.Select(value => (JsonNode)value)],
    };
}

/// <summary>The values of <see cref="ProblemMembers.Reason"/>.</summary>
internal static class ProblemReasons
{
    /// <summary><c>idempotency-conflict</c>: the key was used for a different request.</summary>
    internal const string DifferentRequest = "different_request";

    /// <summary><c>idempotency-conflict</c>: the first request with the key is still running.</summary>
    internal const string InProgress = "in_progress";

    /// <summary><c>idempotency-conflict</c>: the first answer had a secret that is shown only once.</summary>
    internal const string OneTimeSecret = "one_time_secret";

    /// <summary><c>not-found</c>: the server does not have the path.</summary>
    internal const string UnknownPath = "unknown_path";

    /// <summary><c>claim-code-invalid</c>: a consent mode does not permit a claim code.</summary>
    internal const string ConsentMode = "consent_mode";

    /// <summary><c>claim-code-invalid</c>: somebody used the code before.</summary>
    internal const string Consumed = "consumed";

    /// <summary><c>claim-code-invalid</c>: the installation has no claim codes.</summary>
    internal const string Disabled = "disabled";

    /// <summary><c>claim-code-invalid</c>: the code is too old.</summary>
    internal const string Expired = "expired";

    /// <summary><c>claim-code-invalid</c>: the text does not have the form of a code.</summary>
    internal const string Malformed = "malformed";

    /// <summary><c>claim-code-invalid</c>: nobody issued the code for this tenant.</summary>
    internal const string Unknown = "unknown";

    /// <summary>Each value.</summary>
    internal static readonly string[] All =
        [DifferentRequest, InProgress, OneTimeSecret, UnknownPath, ConsentMode, Consumed, Disabled, Expired, Malformed, Unknown];
}
