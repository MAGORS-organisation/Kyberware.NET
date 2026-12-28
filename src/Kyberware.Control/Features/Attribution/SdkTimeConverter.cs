using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kyberware.Control.Features.Attribution;

/// <summary>Reads a time of an SDK request. Without <c>Z</c> and without an offset, it is UTC.</summary>
/// <remarks>
/// The serializer reads such a time in the time zone of the server. Each form of a time that the serializer reads stays
/// permitted, because an installed app sends what it sends.
/// </remarks>
internal sealed class SdkTimeConverter : JsonConverter<DateTimeOffset>
{
    /// <inheritdoc />
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        // The reader says "unspecified" only for a text without Z and without an offset.
        DateTime time = reader.GetDateTime();

        return time.Kind == DateTimeKind.Unspecified ? new DateTimeOffset(time, TimeSpan.Zero) : reader.GetDateTimeOffset();
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
