using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Features.Shared;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Kyberware.Control.Infrastructure.OpenApi;

/// <summary>Adds the parts that the operations share, and makes the schemas agree with <c>docs/api-stability.md</c>.</summary>
/// <remarks>
/// The framework writes one schema for each type and does not know whether a client sends or receives it. A client must
/// accept new members and new values of an answer, so an answer closes neither of them. An answer omits a member that has no
/// value, so it has no <c>null</c>, and each other member is always present.
/// </remarks>
internal sealed partial class DocumentContractTransformer : IOpenApiDocumentTransformer
{
    /// <summary>Security scheme of an API key and of an access token of the identity provider.</summary>
    internal const string ApiKeyScheme = "ApiKey";

    /// <summary>Security scheme of an SDK key.</summary>
    internal const string SdkKeyScheme = "SdkKey";

    /// <summary>The shared parameter with the idempotency key.</summary>
    internal const string IdempotencyKey = "IdempotencyKey";

    /// <summary>The shared header of a stored answer.</summary>
    internal const string IdempotencyReplayed = "IdempotencyReplayed";

    /// <summary>The shared header with the version of the management API.</summary>
    internal const string ApiVersion = "ApiVersion";

    private const string ProblemSchema = nameof(ProblemDetails);

    /// <summary>Each problem status that an operation can have. An operation with another one makes the document fail.</summary>
    private static readonly (int Status, string Description)[] Problems =
    [
        (400, "The request is not valid. In an answer of `/api/v1/*` with the type `validation-failed`, `errors` names the member or the parameter."),
        (401, "The credential is missing, not known, or not active."),
        (403, "The credential does not have the necessary scope or role."),
        (404, "The resource does not exist in the tenant of the credential."),
        (409, "The request does not agree with the present state of the resource, or the `Idempotency-Key` was used before."),
        (413, $"The body of the request is too large. On `/api/v1/*`, it can have at most {BodyLimitMiddleware.MaxBytes / (1024 * 1024)} MiB, or less when the text of the route says so."),
        (415, "The `Content-Type` of the request is not supported."),
        (422, "The target URL is not safe, or the short link is too large."),
        (429, "A rate limit is exceeded."),
        (503, "A dependency, for example the database, does not answer. The request can be sent again."),
    ];

    /// <summary>Name of the shared answer for a problem status, for example <c>NotFound</c>.</summary>
    internal static string AnswerName(int status) =>
        Array.Exists(Problems, problem => problem.Status == status)
            ? ((HttpStatusCode)status).ToString()
            : throw new InvalidOperationException($"{nameof(DocumentContractTransformer)} has no shared answer for the status {status}.");

    /// <inheritdoc />
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        document.Components ??= new OpenApiComponents();
        IDictionary<string, IOpenApiSchema> schemas = document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);

        AddCredentials(document);
        AddShared(document);
        DescribeProblem((OpenApiSchema)schemas[ProblemSchema]);

        HashSet<string> management = Reachable(schemas, Operations(document, IsManagement).SelectMany(RequestSchemas));
        HashSet<string> others = Reachable(schemas, Operations(document, path => !IsManagement(path)).SelectMany(RequestSchemas));
        HashSet<string> answers = Reachable(schemas, Operations(document).SelectMany(AnswerSchemas));

        ListValues(document, schemas, answers);
        SetLimits(document, schemas, answers);

        foreach ((string name, OpenApiSchema schema) in schemas.Select(entry => (entry.Key, (OpenApiSchema)entry.Value)))
        {
            if (answers.Contains(name))
            {
                Open(schema);

                if (!management.Contains(name) && !others.Contains(name) && name != ProblemSchema)
                {
                    OmitNull(schema);
                }
            }
            else if (others.Contains(name))
            {
                // An app can be newer than the server, so an SDK route ignores a member that it does not know. The form for
                // abuse reports does it too.
                schema.AdditionalPropertiesAllowed = true;
            }

            OneLine(schema);
        }

        foreach (OpenApiOperation operation in Operations(document))
        {
            OneLine(operation);
        }

        return Task.CompletedTask;
    }

    private static void AddCredentials(OpenApiDocument document)
    {
        _ = document.AddComponent(ApiKeyScheme, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description =
                "An API key, as a bearer token or in the header `X-Api-Key`. It has the form "
                + "`kyberware_<prefix>_<secret>`. The control plane stores only its Argon2id hash, so you cannot get a lost key "
                + "back: create a new one. If the installation has single sign-on (OIDC), an access token of the identity "
                + "provider is permitted too, as a bearer token.",
        });
        _ = document.AddComponent(SdkKeyScheme, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            Name = "X-Kyberware-Sdk-Key",
            In = ParameterLocation.Header,
            Description =
                "The SDK key of an app, in the header `X-Kyberware-Sdk-Key` or as a bearer token "
                + "(`Authorization: Bearer <SDK key>`). Only the routes below `/v1` accept it. Each person who has the app can "
                + "read the key.",
        });
    }

    /// <summary>Adds what several operations use. A reference finds only a component that <c>AddComponent</c> added.</summary>
    private static void AddShared(OpenApiDocument document)
    {
        foreach ((int status, string description) in Problems)
        {
            OpenApiResponse answer = new()
            {
                Description = description,
                Headers = new Dictionary<string, IOpenApiHeader>(StringComparer.Ordinal)
                {
                    // The SDK routes share these answers, and their answers do not have the header.
                    [ManagementApiVersion.Header] = VersionHeader(isRequired: false),
                },
                Content = new Dictionary<string, IOpenApiMediaType>(StringComparer.Ordinal)
                {
                    [KyberwareProblem.ContentType] = new OpenApiMediaType { Schema = new OpenApiSchemaReference(ProblemSchema, document) },
                },
            };

            if (status is StatusCodes.Status429TooManyRequests or StatusCodes.Status503ServiceUnavailable)
            {
                answer.Headers["Retry-After"] = new OpenApiHeader
                {
                    Required = true,
                    Description = "The number of seconds until a new attempt can be successful.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32", Minimum = "1" },
                };
            }

            // The answers that a handler gives. The idempotency filter stores them too, and sends them again.
            if (status is StatusCodes.Status400BadRequest or StatusCodes.Status404NotFound or StatusCodes.Status409Conflict or StatusCodes.Status422UnprocessableEntity)
            {
                answer.Headers[IdempotencyFilter.ReplayedHeaderName] = new OpenApiHeaderReference(IdempotencyReplayed, document);
            }

            _ = document.AddComponent(AnswerName(status), answer);
        }

        _ = document.AddComponent(ApiVersion, VersionHeader(isRequired: true));
        _ = document.AddComponent(IdempotencyReplayed, new OpenApiHeader
        {
            Description = "`true` when this is the stored answer of an earlier request with the same `Idempotency-Key`. If not, the header is absent.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Enum = ["true"] },
        });
        _ = document.AddComponent(IdempotencyKey, new OpenApiParameter
        {
            Name = IdempotencyFilter.HeaderName,
            In = ParameterLocation.Header,
            Description = "A value of your own, for example a UUID, for a request that you can send again.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = IdempotencyFilter.MaxKeyLength },
        });
    }

    private static OpenApiHeader VersionHeader(bool isRequired) => new()
    {
        Required = isRequired,
        Description = "The major version of the management API. Each answer of `/api/v1/*` has it.",
        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Examples = [ManagementApiVersion.Value] },
    };

    private static void DescribeProblem(OpenApiSchema problem)
    {
        problem.Description = "An error (RFC 9457).";
        problem.Properties ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        OmitNull(problem);
        problem.Required = new HashSet<string>(["type", "title", "status", ProblemMembers.TraceId], StringComparer.Ordinal);

        Describe("type", "The kind of the error. Use this member in a program. An error that has no type of its own has `about:blank`.");
        Describe("title", "A short English text about the kind of the error.");
        Describe("status", "The HTTP status.");
        Describe("detail", "What went wrong in this request, as an English text for a person.");
        Describe("instance", "The path of the request. Only some errors of the SDK routes and of `POST /api/v1/claim-codes` have it.");

        foreach ((string member, OpenApiSchema schema) in ProblemMembers.Schemas())
        {
            problem.Properties[member] = schema;
        }

        ((OpenApiSchema)problem.Properties["type"]).Examples = [.. ProblemCodes.All.Select(code => (JsonNode)code)];

        void Describe(string member, string text) => problem.Properties![member].Description = text;
    }

    private static void ListValues(OpenApiDocument document, IDictionary<string, IOpenApiSchema> schemas, HashSet<string> answers)
    {
        foreach ((Type type, string property, IReadOnlyList<string> values, bool acceptsOthers) in KnownValues.Members)
        {
            string member = JsonNamingPolicy.SnakeCaseLower.ConvertName(property);
            SetValues(schemas[type.Name].Properties![member], values, isOpen: acceptsOthers || answers.Contains(type.Name));
        }

        foreach ((string name, IReadOnlyList<string> values, string[] operations) in KnownValues.Parameters)
        {
            foreach (OpenApiOperation operation in operations.Select(id => Operations(document).Single(candidate => candidate.OperationId == id)))
            {
                SetValues(operation.Parameters!.Single(candidate => candidate.Name == name).Schema!, values, isOpen: false);
            }
        }
    }

    private static void SetValues(IOpenApiSchema schema, IReadOnlyList<string> values, bool isOpen)
    {
        OpenApiSchema target = (OpenApiSchema)(schema.Items ?? schema);
        List<JsonNode> list = [.. values.Select(value => (JsonNode)value)];

        if (isOpen)
        {
            target.Examples = list;
            return;
        }

        if (target.Type?.HasFlag(JsonSchemaType.Null) == true)
        {
            // JSON null: a request can clear the member.
            list.Add(JsonNullSentinel.JsonNull);
        }

        target.Enum = list;
    }

    private static void SetLimits(OpenApiDocument document, IDictionary<string, IOpenApiSchema> schemas, HashSet<string> answers)
    {
        foreach ((Type type, string property, int? least, int? most) in KnownLimits.Members)
        {
            Limit(Member(type, property), least, most);
        }

        foreach ((Type type, string property, int? least, int most) in KnownLimits.Items)
        {
            Limit((OpenApiSchema)Member(type, property).Items!, least, most);
        }

        foreach ((Type type, string property, int most, int mostOfAName, int mostOfAValue) in KnownLimits.Maps)
        {
            OpenApiSchema map = Member(type, property);
            map.MaxProperties = most;
            map.PropertyNames = new OpenApiSchema { MaxLength = mostOfAName };
            Limit((OpenApiSchema)map.AdditionalProperties!, null, mostOfAValue);
        }

        foreach ((string name, string operation, int least, int most) in KnownLimits.Parameters)
        {
            IOpenApiParameter parameter = Operations(document).Single(candidate => candidate.OperationId == operation).Parameters!.Single(candidate => candidate.Name == name);
            Limit((OpenApiSchema)parameter.Schema!, least, most);
        }

        OpenApiSchema value = Member(typeof(EventDto), nameof(EventDto.Value));
        value.ExclusiveMinimum = (-RecordEvents.MaxEventValue).ToString(CultureInfo.InvariantCulture);
        value.ExclusiveMaximum = RecordEvents.MaxEventValue.ToString(CultureInfo.InvariantCulture);

        OpenApiSchema Member(Type type, string property) =>
            answers.Contains(type.Name)
                ? throw new InvalidOperationException($"An answer has {type.Name} too, so {nameof(KnownLimits)} cannot have it. Write the limit into the text of {property}.")
                : (OpenApiSchema)schemas[type.Name].Properties![JsonNamingPolicy.SnakeCaseLower.ConvertName(property)];
    }

    /// <summary>Limits the characters of a text, or the items of a list.</summary>
    private static void Limit(OpenApiSchema schema, int? least, int? most)
    {
        if (schema.Type?.HasFlag(JsonSchemaType.Array) == true)
        {
            (schema.MinItems, schema.MaxItems) = (least, most);
        }
        else
        {
            (schema.MinLength, schema.MaxLength) = (least, most);
        }
    }

    private static bool IsManagement(string path) => path.StartsWith(ManagementApi.Path + "/", StringComparison.Ordinal);

    private static IEnumerable<OpenApiOperation> Operations(OpenApiDocument document, Func<string, bool>? where = null) =>
        document.Paths.Where(path => where?.Invoke(path.Key) ?? true).SelectMany(path => path.Value.Operations?.Values.AsEnumerable() ?? []);

    private static IEnumerable<IOpenApiSchema> RequestSchemas(OpenApiOperation operation) =>
        (operation.RequestBody?.Content?.Values.Select(media => media.Schema) ?? [])
        .Concat(operation.Parameters?.Select(parameter => parameter.Schema) ?? [])
        .OfType<IOpenApiSchema>();

    private static IEnumerable<IOpenApiSchema> AnswerSchemas(OpenApiOperation operation) =>
        (operation.Responses?.Values ?? Enumerable.Empty<IOpenApiResponse>())
        .SelectMany(answer => answer.Content?.Values.Select(media => media.Schema) ?? [])
        .OfType<IOpenApiSchema>();

    /// <summary>The names of the schemas that some places use, also inside of each other.</summary>
    private static HashSet<string> Reachable(IDictionary<string, IOpenApiSchema> schemas, IEnumerable<IOpenApiSchema> roots)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        Stack<IOpenApiSchema> open = new(roots);

        while (open.TryPop(out IOpenApiSchema? schema))
        {
            if (schema is OpenApiSchemaReference { Reference.Id: { } id })
            {
                if (names.Add(id))
                {
                    open.Push(schemas[id]);
                }

                continue;
            }

            foreach (IOpenApiSchema part in Parts(schema))
            {
                open.Push(part);
            }
        }

        return names;
    }

    private static IEnumerable<IOpenApiSchema> Parts(IOpenApiSchema schema) =>
        (schema.Properties?.Values.AsEnumerable() ?? [])
        .Concat(schema.OneOf ?? [])
        .Concat(schema.AnyOf ?? [])
        .Concat(schema.AllOf ?? [])
        .Append(schema.Items)
        .Append(schema.AdditionalProperties)
        .OfType<IOpenApiSchema>();

    /// <summary>Permits what a new release can add to an answer: a member and a value.</summary>
    private static void Open(OpenApiSchema schema)
    {
        schema.AdditionalPropertiesAllowed = true;

        if (schema.Enum is { Count: > 0 } values)
        {
            schema.Examples = values;
            schema.Enum = null;
        }
    }

    /// <summary>Says that a member without a value is absent, and that each other member is always there.</summary>
    private static void OmitNull(OpenApiSchema schema)
    {
        foreach ((string name, IOpenApiSchema member) in schema.Properties?.ToArray() ?? [])
        {
            schema.Required ??= new HashSet<string>(StringComparer.Ordinal);

            if (member.OneOf is { Count: 2 } options && options.Any(option => option.Type == JsonSchemaType.Null))
            {
                schema.Properties![name] = options.Single(option => option.Type != JsonSchemaType.Null);
                _ = schema.Required.Remove(name);
            }
            else if (member is OpenApiSchema { Type: { } type } own && type.HasFlag(JsonSchemaType.Null))
            {
                own.Type = type & ~JsonSchemaType.Null;
                _ = schema.Required.Remove(name);
            }
            else
            {
                _ = schema.Required.Add(name);
            }
        }
    }

    /// <summary>Joins the lines of the comments in an operation: the ones of its parameters and of its body.</summary>
    private static void OneLine(OpenApiOperation operation)
    {
        foreach (OpenApiParameter parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
        {
            parameter.Description = Joined(parameter.Description);
        }

        if (operation.RequestBody is OpenApiRequestBody body)
        {
            body.Description = Joined(body.Description);
        }
    }

    /// <summary>Joins the lines of a comment. The compiler keeps its line breaks, which differ between Windows and Linux.</summary>
    private static void OneLine(IOpenApiSchema schema)
    {
        switch (schema)
        {
            case OpenApiSchemaReference reference:
                reference.Description = Joined(reference.Description);
                return;
            case OpenApiSchema own:
                own.Description = Joined(own.Description);
                break;
            default:
                break;
        }

        foreach (IOpenApiSchema part in Parts(schema))
        {
            OneLine(part);
        }
    }

    private static string? Joined(string? text) => text is null ? null : LineBreak().Replace(text, " ").Trim();

    [GeneratedRegex(@"[ \t]*\r?\n[ \t]*", RegexOptions.CultureInvariant)]
    private static partial Regex LineBreak();
}
