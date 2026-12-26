using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Reads the link of a row for a dry run, as strictly as the server reads a row of an import: at each level, a member that
/// the API does not have or that appears twice, an enumeration value that is a number, and a time without <c>Z</c> and
/// without an offset are refused.
/// </summary>
internal static class StrictLinkReader
{
    /// <summary>What a time must have.</summary>
    private const string TimeRule = "must be a time with Z or an offset, for example 2026-12-24T18:00:00Z.";

    /// <summary>The form of a time, without and with a fraction of a second.</summary>
    private static readonly string[] TimeFormats = ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

    /// <summary>Checks the values, but not the names of the members.</summary>
    private static readonly JsonSerializerOptions Values = CreateOptions(strictNames: false);

    /// <summary>Checks the values and the names of the members.</summary>
    private static readonly JsonSerializerOptions Everything = CreateOptions(strictNames: true);

    /// <summary>Reads a link.</summary>
    /// <param name="link">The link of the row.</param>
    /// <param name="request">The link as a request.</param>
    /// <param name="problem">Why the server would refuse it, as the detail of the row.</param>
    /// <returns><see langword="true"/> when the server can read the link.</returns>
    public static bool TryRead(JsonObject link, [NotNullWhen(true)] out CreateLinkRequest? request, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(link);

        request = null;
        if (Failure(link, Values, out _) is { } value)
        {
            string text = value.Message.EndsWith(TimeRule, StringComparison.Ordinal) ? TimeRule : "is not complete or does not have the correct type.";
            problem = "The row is not a valid link: the value of \"" + Field(value) + "\" " + text;
            return false;
        }

        if (Failure(link, Everything, out request) is { } name)
        {
            problem = "The row is not a valid link: the field \"" + Field(name) + "\" is unknown or appears twice.";
            return false;
        }

        problem = request is null ? ImportReader.NotAnObjectMessage : null;
        return request is not null;
    }

    /// <summary>Tries to read a link with the options given.</summary>
    /// <param name="link">The link of the row.</param>
    /// <param name="options">How strictly to read.</param>
    /// <param name="request">The link as a request, or <see langword="null"/>.</param>
    /// <returns>What is wrong, or <see langword="null"/>.</returns>
    private static JsonException? Failure(JsonObject link, JsonSerializerOptions options, out CreateLinkRequest? request)
    {
        try
        {
            request = link.Deserialize<CreateLinkRequest>(options);
            return null;
        }
        catch (JsonException ex)
        {
            request = null;
            return ex;
        }
    }

    /// <summary>The member that a failure is about, for example <c>routing_rules[0].then</c>.</summary>
    /// <param name="exception">The failure.</param>
    /// <returns>The path of the member in the link.</returns>
    private static string Field(JsonException exception) =>
        exception.Path is { Length: > 2 } path && path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : "link";

    /// <summary>The wire format of the API, read as the server reads a request.</summary>
    /// <param name="strictNames">Whether an unknown member and a member that appears twice are refused.</param>
    /// <returns>The options.</returns>
    private static JsonSerializerOptions CreateOptions(bool strictNames)
    {
        JsonSerializerOptions options = new(KyberwareJson.Default)
        {
            UnmappedMemberHandling = strictNames ? JsonUnmappedMemberHandling.Disallow : JsonUnmappedMemberHandling.Skip,
            AllowDuplicateProperties = !strictNames,
        };
        options.Converters.Clear();
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        options.Converters.Add(new TimeConverter());
        return options;
    }

    /// <summary>Reads a time that names one instant everywhere.</summary>
    private sealed class TimeConverter : JsonConverter<DateTimeOffset>
    {
        /// <inheritdoc />
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            string? text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;

            // The format also takes a text that ends after the seconds, so the end is checked here.
            bool hasOffset = text is { Length: > 6 } && (text[^1] == 'Z' || text[^6] is '+' or '-');
            return hasOffset && DateTimeOffset.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset time)
                ? time
                : throw new JsonException(TimeRule);
        }

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }
}
