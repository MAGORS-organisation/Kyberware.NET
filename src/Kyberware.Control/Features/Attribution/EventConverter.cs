using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Kyberware.Domain.Contracts;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// Reads one event of <c>POST /v1/events</c>, also one that is <c>null</c> or has half of a character in a text.
/// </summary>
/// <remarks>
/// An emoji has two UTF-16 code units, and a web app that cuts a title itself can leave one of them alone. JSON carries it as
/// an escape, for example <c>\ud83d</c>, but a text cannot have it. Without this converter, the whole request is not readable
/// then, and the SDK drops each event of the batch. With it, <see cref="RecordEvents"/> rejects only this event.
/// </remarks>
internal sealed class EventConverter : JsonConverter<EventDto>
{
    /// <summary>The metadata that reads a batch with this converter.</summary>
    internal static JsonTypeInfo<EventBatchDto> Batch { get; } = CreateBatch();

    /// <inheritdoc />
    public override bool HandleNull => true;

    /// <inheritdoc />
    public override EventDto? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Null && !HasHalfOfACharacter(reader))
        {
            return JsonSerializer.Deserialize(ref reader, AttributionJsonContext.Default.EventDto);
        }

        _ = reader.TrySkip();

        // An unknown type is rejected.
        return new EventDto { Type = string.Empty };
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, EventDto value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, AttributionJsonContext.Default.EventDto);

    /// <summary>Looks at each text of the event, the names of its properties included.</summary>
    /// <param name="ahead">A copy of the reader, so that the reader itself stays at the start of the event.</param>
    /// <returns><see langword="true"/> when a text cannot be read.</returns>
    private static bool HasHalfOfACharacter(Utf8JsonReader ahead)
    {
        int depth = ahead.CurrentDepth;

        while (ahead.Read() && ahead.CurrentDepth > depth)
        {
            if (ahead.ValueIsEscaped)
            {
                try
                {
                    _ = ahead.GetString();
                }
                catch (InvalidOperationException)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static JsonTypeInfo<EventBatchDto> CreateBatch()
    {
        JsonSerializerOptions options = new(AttributionJsonContext.Default.Options) { Converters = { new EventConverter() } };
        options.MakeReadOnly();

        return options.GetTypeInfo<EventBatchDto>();
    }
}
