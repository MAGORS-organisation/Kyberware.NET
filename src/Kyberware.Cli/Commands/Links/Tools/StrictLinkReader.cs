using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Reads the link of a row for a dry run with the rules of the server (<see cref="KyberwareJson.AddRequestRules"/>): at each
/// level, a member that the API does not have or that appears twice, a value of an enumeration that is not exactly one of
/// its names, and a text that is not a time are refused. As on the server, a time without <c>Z</c> and without an offset is
/// UTC.
/// </summary>
internal static class StrictLinkReader
{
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
            // The sentences of our own converters start with "The value" and then say what it must be.
            bool saysWhatIsRight = value.Message == Rfc3339.Expected
                || value.Message.StartsWith(EnumNameConverter.Expected, StringComparison.Ordinal);
            string text = saysWhatIsRight ? value.Message["The value ".Length..] : "is not complete or does not have the correct type.";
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
        JsonSerializerOptions options = new(KyberwareJson.Default);
        KyberwareJson.AddRequestRules(options);
        if (!strictNames)
        {
            options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip;
            options.AllowDuplicateProperties = true;
        }

        return options;
    }
}
