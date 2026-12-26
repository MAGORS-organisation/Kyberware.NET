using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Kyberware.Domain.Serialization;

/// <summary>
/// Reads a time of a request to the management API. A time without <c>Z</c> and without an offset is refused, because it
/// names a different instant on two computers with different time zones.
/// </summary>
/// <remarks>
/// <para>
/// The control plane reads each query string and each body with this rule, and the CLI client checks the rows of an import
/// with it before it sends them. The rule has no second copy, so a change here is a change everywhere.
/// </para>
/// <para>
/// A fraction of a second can have more digits than .NET stores, and the seconds can be absent: other languages write a
/// time in these forms, and it still names one instant.
/// </para>
/// </remarks>
public static partial class Rfc3339
{
    /// <summary>What a time must be, as the end of a sentence about it.</summary>
    public const string Rule =
        "must be a time with Z or an offset, for example 2026-12-24T18:00:00Z or 2026-12-24T19:00:00+01:00.";

    /// <summary>What a client is told that sends something else.</summary>
    public const string Expected = "The value " + Rule;

    private static readonly string[] Formats =
        ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mmK"];

    /// <summary>Reads a time.</summary>
    /// <param name="text">The text of the request.</param>
    /// <param name="time">The time, in UTC.</param>
    /// <returns><see langword="true"/> when the text names one instant.</returns>
    public static bool TryParse([NotNullWhen(true)] string? text, out DateTimeOffset time)
    {
        time = default;

        return text is not null
            && DateTimeOffset.TryParseExact(
                DigitsAfterTheSeventh().Replace(text, string.Empty),
                Formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out time)
            // Without the next line, a time without an offset is UTC, in a body and in a query string.
            && (text.EndsWith('Z') || text[^6] is '+' or '-');
    }

    /// <summary>The digits of a fraction that .NET does not store. Its own JSON reader cuts them in the same way.</summary>
    [GeneratedRegex(@"(?<=\.[0-9]{7})[0-9]+")]
    private static partial Regex DigitsAfterTheSeventh();
}

/// <summary>Reads the times in the body of a request with <see cref="Rfc3339"/>, and writes a time as .NET does.</summary>
public sealed class Rfc3339Converter : JsonConverter<DateTimeOffset>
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
