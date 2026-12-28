using System.Text.Json.Serialization.Metadata;

namespace Kyberware.Domain.Serialization;

/// <summary>
/// The two serializer configurations used across the product. Both instances are created once and
/// shared: <see cref="JsonSerializerOptions"/> caches its metadata, so a per call instance would
/// throw the cache away on every request.
/// </summary>
public static class KyberwareJson
{
    /// <summary>
    /// The wire format for every Kyberware payload: snake_case property names, enums as snake_case
    /// strings, <see langword="null"/> values omitted when writing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reading is strict about the form: property matching is case sensitive, trailing commas and
    /// comments are rejected, and the depth is capped at 32, so a hostile payload cannot exhaust the
    /// stack. An unknown member is not an error here, because the reader can be older than the writer,
    /// for example a CLI that reads the answer of a newer server. The body of a management request has
    /// stricter rules: <see cref="AddRequestRules"/>.
    /// </para>
    /// <para>
    /// Dictionary keys keep their original spelling: UTM parameters, query parameters and
    /// attribution evidence are data, not identifiers, and renaming them would corrupt them.
    /// </para>
    /// <para>
    /// On the hot path do not serialize through these options; pass the matching
    /// <see cref="KyberwareDomainJsonContext"/> metadata instead, which avoids reflection entirely.
    /// </para>
    /// </remarks>
    public static JsonSerializerOptions Default { get; } = CreateDefault();

    /// <summary>
    /// Options for the Apple App Site Association and Android asset links documents.
    /// </summary>
    /// <remarks>
    /// These files have a schema imposed by Apple and Google whose keys are <c>"/"</c>, <c>"#"</c>,
    /// <c>"?"</c>, <c>"appIDs"</c> and <c>"sha256_cert_fingerprints"</c>. No naming policy is applied,
    /// so the literal names declared with <see cref="JsonPropertyNameAttribute"/> survive verbatim;
    /// a snake_case policy here would produce a file that both operating systems silently ignore.
    /// </remarks>
    public static JsonSerializerOptions WellKnown { get; } = CreateWellKnown();

    /// <summary>What a client is told that sends a member that the contract does not have.</summary>
    public const string UnknownMember = "This member does not exist. The names of all members are in snake_case.";

    /// <summary>
    /// Gives options the wire format of <see cref="Default"/>. The control plane does this with the options of its HTTP
    /// pipeline, so there is only one place that says how a payload looks.
    /// </summary>
    /// <param name="options">The options, before their first use.</param>
    public static void Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.DictionaryKeyPolicy = null;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.PropertyNameCaseInsensitive = false;
        options.AllowTrailingCommas = false;
        options.ReadCommentHandling = JsonCommentHandling.Disallow;
        options.NumberHandling = JsonNumberHandling.Strict;
        options.UnknownTypeHandling = JsonUnknownTypeHandling.JsonElement;
        options.WriteIndented = false;
        options.MaxDepth = MaxDocumentDepth;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        options.TypeInfoResolver = (options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver())
            .WithAddedModifier(Change.UseValues)
            .WithAddedModifier(WriteKnownNames);
    }

    /// <summary>
    /// Writes the platforms and the channels of a routing rule as the OpenAPI document has them. In a request, upper and lower
    /// case make no difference, and a rule is stored as it came.
    /// </summary>
    private static void WriteKnownNames(JsonTypeInfo type)
    {
        if (type.Type != typeof(RuleCondition))
        {
            return;
        }

        foreach (JsonPropertyInfo member in type.Properties.Where(member => member.Name is "platform" or "channel"))
        {
            Func<object, object?> get = member.Get!;
            member.Get = condition => get(condition) is string?[] names ? Array.ConvertAll(names, name => name?.ToLowerInvariant()) : null;
        }
    }

    /// <summary>
    /// Adds the rules for the body of a management request to the ones of <see cref="Configure"/>: a member that the contract
    /// does not have and a member that is there two times are refused, because each of them would change the result without a
    /// sign. A value of an enumeration must be exactly one of its names (<see cref="EnumNameConverter"/>), and a time without
    /// an offset is UTC (<see cref="Rfc3339"/>).
    /// </summary>
    /// <remarks>
    /// The control plane reads the bodies with these rules, and the CLI client checks the rows of an import with them.
    /// </remarks>
    /// <param name="options">Options with the wire format of <see cref="Default"/>.</param>
    public static void AddRequestRules(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.AllowDuplicateProperties = false;
        options.TypeInfoResolver = options.TypeInfoResolver!.WithAddedModifier(RefuseExtensionData);

        // The first converter that knows a type reads it, so these two are in front of the ones of the wire format.
        options.Converters.Insert(0, new EnumNameConverter());
        options.Converters.Insert(1, new Rfc3339Converter());
    }

    /// <summary>
    /// Refuses an unknown member also for a type that has a place for it, for example <see cref="RuleCondition.Unknown"/>. The
    /// serializer does not apply <see cref="JsonSerializerOptions.UnmappedMemberHandling"/> to such a type. An answer still has
    /// these members.
    /// </summary>
    private static void RefuseExtensionData(JsonTypeInfo type)
    {
        foreach (JsonPropertyInfo member in type.Properties)
        {
            if (member.IsExtensionData && type.Options.UnmappedMemberHandling == JsonUnmappedMemberHandling.Disallow)
            {
                member.Set = static (_, _) => throw new JsonException(UnknownMember);
            }
        }
    }

    /// <summary>Builds the shared wire format options.</summary>
    private static JsonSerializerOptions CreateDefault()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.General);
        Configure(options);

        return options;
    }

    /// <summary>Builds the options for the well known documents.</summary>
    private static JsonSerializerOptions CreateWellKnown() => new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = null,
        DictionaryKeyPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = false,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        WriteIndented = false,
        MaxDepth = MaxDocumentDepth,
    };

    /// <summary>Nesting limit for every document the product reads or writes.</summary>
    private const int MaxDocumentDepth = 32;
}
