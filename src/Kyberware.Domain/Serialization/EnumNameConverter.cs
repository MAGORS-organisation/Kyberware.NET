namespace Kyberware.Domain.Serialization;

/// <summary>
/// Reads an enumeration value of a request only by its exact name, for example <c>app_or_store</c>. It writes each value,
/// also a number that has no name. It writes such a number as a text, because the OpenAPI document promises a text.
/// </summary>
/// <remarks>
/// <see cref="JsonStringEnumConverter"/> can refuse a number too, but then it also refuses to write one. The control plane
/// accepted a number until <c>1.0.0-a3</c> and stored it in a campaign. One such campaign would then make the answer with
/// the list of all campaigns impossible. The converter of .NET also reads two names with a comma between them as one value,
/// and spellings that the contract does not have, for example <c>WEB</c> and <c>AppOrStore</c>.
/// </remarks>
public sealed class EnumNameConverter : JsonConverterFactory
{
    /// <summary>The start of what a client is told that sends something else. The permitted names follow.</summary>
    public const string Expected = "The value must be one of: ";

    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);

        return typeToConvert.IsEnum;
    }

    /// <inheritdoc />
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(NameConverter<>).MakeGenericType(typeToConvert))!;

    private sealed class NameConverter<T> : JsonConverter<T>
        where T : struct, Enum
    {
        private readonly Dictionary<string, T> _values = Enum.GetValues<T>().ToDictionary(NameOf, StringComparer.Ordinal);

        /// <inheritdoc />
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && _values.TryGetValue(reader.GetString()!, out T value)
                ? value
                : throw new JsonException(Expected + string.Join(", ", _values.Keys) + ".");

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (Enum.IsDefined(value))
            {
                writer.WriteStringValue(NameOf(value));
            }
            else
            {
                writer.WriteStringValue(value.ToString("D"));
            }
        }

        private static string NameOf(T value) => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
    }
}
