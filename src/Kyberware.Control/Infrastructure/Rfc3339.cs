using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kyberware.Control.Infrastructure;

/// <summary>
/// Reads a time of a request. A time without <c>Z</c> and without an offset is refused, because .NET would read it in
/// the time zone of the server.
/// </summary>
internal static class Rfc3339
{
    /// <summary>What a request must send.</summary>
    internal const string Expected = "The value must be a time with Z or an offset, for example 2026-12-24T18:00:00Z.";

    private static readonly string[] Formats = ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

    /// <summary>Reads a time.</summary>
    /// <param name="text">The text of the request.</param>
    /// <param name="time">The time, in UTC.</param>
    /// <returns><see langword="true"/> when the text names one instant.</returns>
    internal static bool TryParse(string? text, out DateTimeOffset time)
    {
        // K also accepts a text that ends after the seconds, so the end is checked here.
        bool hasOffset = text is { Length: > 6 } && (text[^1] == 'Z' || text[^6] is '+' or '-');

        return DateTimeOffset.TryParseExact(
            text,
            Formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal,
            out time) && hasOffset;
    }
}

/// <summary>Reads the times in the body of a request with <see cref="Rfc3339"/>.</summary>
internal sealed class Rfc3339Converter : JsonConverter<DateTimeOffset>
{
    /// <inheritdoc />
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && Rfc3339.TryParse(reader.GetString(), out DateTimeOffset time)
            ? time
            : throw new JsonException();

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value);
    }
}
