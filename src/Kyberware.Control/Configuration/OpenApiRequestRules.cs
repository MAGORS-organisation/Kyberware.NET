using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Kyberware.Control.Configuration;

/// <summary>
/// Corrects three things that the JSON options do to the OpenAPI document.
/// </summary>
/// <remarks>
/// <para>
/// The generator reads the options that the control plane reads a body with. It then says of each schema that it has no
/// other members, also of an answer. But a new release can add a member to an answer, and a client must accept it. Only
/// a schema that is in the body of a management request, and nowhere else, stays closed.
/// </para>
/// <para>
/// The generator does not know what a converter of our own reads, so a time would have no type, and an enumeration would
/// not have its names.
/// </para>
/// <para>
/// For a member that is an object, the generator reads from its declared type whether it can be <c>null</c>. In the body of
/// a <c>PATCH</c>, this type is <see cref="Change{T}"/>, so the document would not say that <c>null</c> clears the member.
/// </para>
/// </remarks>
internal sealed class OpenApiRequestRules : IOpenApiDocumentTransformer, IOpenApiSchemaTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);

        Type type = context.JsonTypeInfo.Type;
        bool nullable = type == typeof(DateTimeOffset?) && context.JsonPropertyInfo is not null;

        if (type == typeof(DateTimeOffset) || type == typeof(DateTimeOffset?))
        {
            schema.Type = nullable ? JsonSchemaType.String | JsonSchemaType.Null : JsonSchemaType.String;
        }
        else if (type.IsEnum)
        {
            schema.Enum = [.. Enum.GetValues(type).Cast<object>().Select(value => JsonSerializer.SerializeToNode(value, context.JsonTypeInfo)!)];
        }

        // Only the schema of the body itself, and not each place that uses it.
        if (context.JsonPropertyInfo is null && schema.Properties is { } members)
        {
            PermitNullForObjects(members, context.JsonTypeInfo);
        }

        return Task.CompletedTask;
    }

    private static void PermitNullForObjects(IDictionary<string, IOpenApiSchema> members, JsonTypeInfo body)
    {
        foreach (JsonPropertyInfo member in body.Properties)
        {
            if (member is { IsSetNullable: true, AttributeProvider: PropertyInfo { PropertyType: { IsGenericType: true } declared } }
                && declared.GetGenericTypeDefinition() == typeof(Change<>)
                && members[member.Name] is { Type: { } types } value
                && !types.HasFlag(JsonSchemaType.Null))
            {
                members[member.Name] = new OpenApiSchema { OneOf = [new OpenApiSchema { Type = JsonSchemaType.Null }, value] };
            }
        }
    }

    /// <inheritdoc />
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        HashSet<string> open = new(StringComparer.Ordinal);

        foreach ((string path, IOpenApiPathItem item) in document.Paths)
        {
            foreach (OpenApiOperation operation in item.Operations?.Values.AsEnumerable() ?? [])
            {
                foreach (IOpenApiResponse response in operation.Responses?.Values.AsEnumerable() ?? [])
                {
                    Visit(response.Content, open);
                }

                if (!path.StartsWith(ManagementApi.Path + "/", StringComparison.Ordinal))
                {
                    Visit(operation.RequestBody?.Content, open);
                }
            }
        }

        foreach (string name in open)
        {
            if (document.Components?.Schemas?.TryGetValue(name, out IOpenApiSchema? found) == true && found is OpenApiSchema schema)
            {
                schema.AdditionalPropertiesAllowed = true;
            }
        }

        return Task.CompletedTask;
    }

    private static void Visit(IDictionary<string, IOpenApiMediaType>? content, HashSet<string> open)
    {
        foreach (IOpenApiMediaType media in content?.Values.AsEnumerable() ?? [])
        {
            Visit(media.Schema, open);
        }
    }

    private static void Visit(IOpenApiSchema? schema, HashSet<string> open)
    {
        if (schema is null || (schema is OpenApiSchemaReference { Reference.Id: { } name } && !open.Add(name)))
        {
            return;
        }

        IEnumerable<IOpenApiSchema?> parts =
        [
            schema.Items,
            schema.AdditionalProperties,
            .. schema.Properties?.Values.AsEnumerable() ?? [],
            .. schema.OneOf ?? [],
            .. schema.AnyOf ?? [],
            .. schema.AllOf ?? [],
        ];

        foreach (IOpenApiSchema? part in parts)
        {
            Visit(part, open);
        }
    }
}
