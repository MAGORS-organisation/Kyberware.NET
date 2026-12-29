using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.OpenApi;

namespace Kyberware.Control.Infrastructure.OpenApi;

/// <summary>
/// Writes into each operation of the OpenAPI document what the pipeline does around the handler: the credential, the
/// answers of each check, the version of the API, the idempotency key and the deprecation.
/// </summary>
/// <remarks>
/// Everything here comes from the metadata of the endpoint, which the pipeline itself reads, so the document cannot say
/// something else than the server does. An endpoint declares only the answers of its own handler, for example <c>404</c>.
/// </remarks>
/// <param name="policies">Knows the credential, the scope and the role of a policy.</param>
internal sealed class OperationContractTransformer(IAuthorizationPolicyProvider policies) : IOpenApiOperationTransformer
{
    /// <summary>Extension with the weakest role that can use the route.</summary>
    internal const string RoleExtension = "x-minimum-role";

    /// <summary>Extension of the routes for the instance operator.</summary>
    internal const string OperatorExtension = "x-instance-operator";

    /// <inheritdoc />
    public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        IList<object> endpoint = context.Description.ActionDescriptor.EndpointMetadata;
        string path = "/" + context.Description.RelativePath;

        // Each route refuses a request with two credentials, and each one can lose its database.
        SortedSet<int> problems = [StatusCodes.Status400BadRequest, StatusCodes.Status503ServiceUnavailable];

        // The text of the route. The framework prefers the comment of the handler, which is for developers of Kyberware.
        operation.Summary = endpoint.OfType<IEndpointSummaryMetadata>().LastOrDefault()?.Summary;
        operation.Description = endpoint.OfType<IEndpointDescriptionMetadata>().LastOrDefault()?.Description;

        // The shared answer 413 has the limit of each other route.
        if (OwnBodyLimit(endpoint) is { MaxRequestBodySize: { } most })
        {
            operation.Description = $"{operation.Description} The body can have at most {most / 1024} KiB.".TrimStart();
        }

        await DescribeCredentialAsync(operation, context, endpoint, problems);
        DescribeAnswers(operation, context, endpoint, path, problems);
        DescribeIdempotency(operation, context, endpoint, problems);
        DescribeDeprecation(operation, endpoint);

        foreach (int status in problems)
        {
            operation.Responses!.Add(
                status.ToString(CultureInfo.InvariantCulture),
                new OpenApiResponseReference(DocumentContractTransformer.AnswerName(status), context.Document));
        }
    }

    private async Task DescribeCredentialAsync(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, IList<object> endpoint, SortedSet<int> problems)
    {
        if (endpoint.OfType<IAllowAnonymous>().Any())
        {
            operation.Security = [];
            return;
        }

        string name = endpoint.OfType<IAuthorizeData>().Select(data => data.Policy).OfType<string>().Single();
        AuthorizationPolicy policy = (await policies.GetPolicyAsync(name))!;
        string scope = policy.Requirements.OfType<KyberwareScopeRequirement>().Single().Scope;
        bool isSdk = policy.AuthenticationSchemes.Contains(KyberwareAuthenticationSchemes.SdkKey);

        operation.Security =
        [
            new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(
                    isSdk ? DocumentContractTransformer.SdkKeyScheme : DocumentContractTransformer.ApiKeyScheme,
                    context.Document)] = [scope],
            },
        ];
        _ = problems.Add(StatusCodes.Status401Unauthorized);

        if (policy.Requirements.OfType<KyberwareRoleRequirement>().SingleOrDefault() is not { MinimumRole: { } role })
        {
            // Each SDK key has the one scope of this policy, so there is no 403.
            return;
        }

        _ = problems.Add(StatusCodes.Status403Forbidden);
        operation.Extensions ??= new Dictionary<string, IOpenApiExtension>(StringComparer.Ordinal);
        operation.Extensions[RoleExtension] = new JsonNodeExtension(role);
        string access = $"Needs the role `{role}`{(role == KyberwareRoles.Owner ? "" : " or a higher one")}. A key that has scopes also needs the scope `{scope}`.";

        if (policy.Requirements.OfType<KyberwareInstanceOperatorRequirement>().Any())
        {
            operation.Extensions[OperatorExtension] = new JsonNodeExtension(true);
            access += " Only the instance operator can use this route.";
        }

        operation.Description = operation.Description is null ? access : operation.Description + "\n\n" + access;
    }

    /// <summary>Leaves the answers of the handler in the operation, and adds each problem to the list.</summary>
    private static void DescribeAnswers(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, IList<object> endpoint, string path, SortedSet<int> problems)
    {
        bool isManagement = path.StartsWith(ManagementApi.Path + "/", StringComparison.Ordinal);

        if (operation.RequestBody is not null)
        {
            _ = problems.Add(StatusCodes.Status415UnsupportedMediaType);
        }

        // With a key, a body above the limit is refused also when the route reads no body. Only the bulk import has no limit.
        if ((operation.RequestBody is not null || endpoint.OfType<IdempotencyMetadata>().Any())
            && OwnBodyLimit(endpoint) is not { MaxRequestBodySize: null })
        {
            _ = problems.Add(StatusCodes.Status413PayloadTooLarge);
        }

        // The same condition as in ControlRateLimitingServiceCollectionExtensions.BuildSafetyNet.
        if (endpoint.OfType<EnableRateLimitingAttribute>().Any()
            || (!endpoint.OfType<DisableRateLimitingAttribute>().Any() && (isManagement || path.StartsWith("/v1/", StringComparison.Ordinal))))
        {
            _ = problems.Add(StatusCodes.Status429TooManyRequests);
        }

        (int Status, IOpenApiResponse Answer)[] declared =
        [
            .. (operation.Responses ?? [])
                .Select(answer => (int.Parse(answer.Key, CultureInfo.InvariantCulture), answer.Value))
                .OrderBy(answer => answer.Item1),
        ];
        problems.UnionWith(declared.Select(answer => answer.Status).Where(status => status >= StatusCodes.Status400BadRequest));
        operation.Responses = [];

        foreach ((int status, IOpenApiResponse answer) in declared.Where(answer => answer.Status < StatusCodes.Status400BadRequest))
        {
            // Without this, the framework can take the text from the comment of the handler.
            answer.Description = endpoint.OfType<IProducesResponseTypeMetadata>().LastOrDefault(produced => produced.StatusCode == status)?.Description
                ?? ReasonPhrases.GetReasonPhrase(status);

            if (isManagement)
            {
                AddHeader(answer, ManagementApiVersion.Header, DocumentContractTransformer.ApiVersion, context);
            }

            operation.Responses.Add(status.ToString(CultureInfo.InvariantCulture), answer);
        }
    }

    private static void DescribeIdempotency(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, IList<object> endpoint, SortedSet<int> problems)
    {
        if (endpoint.OfType<IdempotencyMetadata>().SingleOrDefault() is not { } idempotency)
        {
            return;
        }

        _ = problems.Add(StatusCodes.Status409Conflict);
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameterReference(DocumentContractTransformer.IdempotencyKey, context.Document));

        if (idempotency.Replay == IdempotentReplay.NeverReplayOneTimeSecret)
        {
            return;
        }

        foreach (IOpenApiResponse success in operation.Responses!.Values)
        {
            AddHeader(success, IdempotencyFilter.ReplayedHeaderName, DocumentContractTransformer.IdempotencyReplayed, context);
        }
    }

    /// <summary>Marks a deprecated route. Its answers do not name the header <c>Deprecation</c>: the text of the document does it.</summary>
    private static void DescribeDeprecation(OpenApiOperation operation, IList<object> endpoint)
    {
        if (endpoint.OfType<DeprecatedRoute>().SingleOrDefault() is { } deprecated)
        {
            operation.Deprecated = true;
            operation.Description = string.Create(
                CultureInfo.InvariantCulture,
                $"Deprecated since {deprecated.Since:yyyy-MM-dd}. Use `{deprecated.Replacement}`.\n\n{operation.Description}").TrimEnd();
        }
    }

    /// <summary>The limit that a route has in place of the one of <see cref="BodyLimitMiddleware"/>.</summary>
    private static IRequestSizeLimitMetadata? OwnBodyLimit(IList<object> endpoint) => endpoint.OfType<IRequestSizeLimitMetadata>().LastOrDefault();

    private static void AddHeader(IOpenApiResponse answer, string name, string shared, OpenApiOperationTransformerContext context)
    {
        OpenApiResponse own = (OpenApiResponse)answer;
        own.Headers ??= new Dictionary<string, IOpenApiHeader>(StringComparer.Ordinal);
        own.Headers[name] = new OpenApiHeaderReference(shared, context.Document);
    }
}
