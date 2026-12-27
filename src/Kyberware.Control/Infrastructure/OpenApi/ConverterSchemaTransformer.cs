using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Kyberware.Control.Infrastructure.OpenApi;

/// <summary>Says in the OpenAPI document what the JSON converters of Kyberware read and write.</summary>
/// <remarks>
/// <para>
/// The generator does not know what a converter of our own reads, so a time would have no type, and an enumeration would
/// not have its names.
/// </para>
/// <para>
/// For a member that is an object, the generator reads from its declared type whether it can be <c>null</c>. In the body of
/// a <c>PATCH</c>, this type is <see cref="Change{T}"/>, so the document would not say that <c>null</c> clears the member.
/// </para>
/// </remarks>
internal sealed class ConverterSchemaTransformer : IOpenApiSchemaTransformer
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
            schema.Type = JsonSchemaType.String;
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
}
