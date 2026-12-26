using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kyberware.Control.Infrastructure;

/// <summary>
/// Reads a time of a request. A time without <c>Z</c> and without an offset is refused, because it names a different
/// instant on two servers with different time zones.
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
    internal static bool TryParse(string? text, out DateTimeOffset time) =>
        DateTimeOffset.TryParseExact(
            text,
            Formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out time)
        && HasOffset(text); // Without this line, a time without an offset is UTC, in a body and in a query string.

    /// <summary>Whether the text ends with <c>Z</c>, <c>+hh:mm</c> or <c>-hh:mm</c>.</summary>
    private static bool HasOffset(string? text) => text is { Length: > 6 } && (text[^1] == 'Z' || text[^6] is '+' or '-');
}

/// <summary>Reads the times in the body of a request with <see cref="Rfc3339"/>, and writes a time as .NET does.</summary>
internal sealed class Rfc3339Converter : JsonConverter<DateTimeOffset>
{
    /// <inheritdoc />
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && Rfc3339.TryParse(reader.GetString(), out DateTimeOffset time)
            ? time
            : throw new JsonException(Rfc3339.Expected);

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value);
    }
}
