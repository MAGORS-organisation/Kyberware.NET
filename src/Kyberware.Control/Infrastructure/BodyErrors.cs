using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Infrastructure;

/// <summary>
/// Turns what the framework says about a body that it cannot read into the <c>errors</c> member of a problem document:
/// the member and what is wrong with it, without the name of a .NET type.
/// </summary>
/// <remarks>
/// The framework gives the JSON path as the key and an English sentence as the text. The path is the part that a client
/// needs. A text that is not in the list gives a general sentence, so a new version of the framework cannot send its own
/// text to a client.
/// </remarks>
internal static partial class BodyErrors
{
    /// <summary>The key of an error that is about the body and not about one member.</summary>
    internal const string Body = "body";

    /// <summary>How the sentences of our own readers start. A client gets such a sentence as it is.</summary>
    private static readonly string[] OwnSentences = [Rfc3339.Expected, EnumNameConverter.Expected, Change.CannotBeNull];

    /// <summary>Reads the errors of a document that the framework made.</summary>
    /// <param name="problem">The document, with the status 400.</param>
    /// <returns>Per member, what is wrong. Never empty.</returns>
    internal static Dictionary<string, string[]> From(ProblemDetails problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        if (problem is HttpValidationProblemDetails validation)
        {
            foreach ((string path, string[] texts) in validation.Errors)
            {
                foreach (string text in texts)
                {
                    Add(errors, path, text);
                }
            }
        }

        // An empty body, and the JSON text null, have no error of their own.
        if (errors.Count == 0)
        {
            errors[Body] = ["The route needs a JSON object as the body."];
        }

        return errors;
    }

    /// <summary>Says in one sentence why a line of a bulk import cannot be read.</summary>
    /// <param name="exception">What the reader said.</param>
    /// <returns>The member and what is wrong with it.</returns>
    internal static string Describe(JsonException exception)
    {
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);
        Add(errors, exception);

        return string.Join(' ', errors.Select(static error => error.Key + ": " + error.Value[0]));
    }

    /// <summary>Adds what the reader said about a document to the errors of a request.</summary>
    /// <param name="errors">Per member, what is wrong.</param>
    /// <param name="exception">What the reader said.</param>
    internal static void Add(Dictionary<string, string[]> errors, JsonException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        Add(errors, exception.Path ?? "$", exception.Message);
    }

    private static void Add(Dictionary<string, string[]> errors, string path, string text)
    {
        // "$" is the body, "$.utm" is a member of it, and "$['a b']" is a member whose name is not one word.
        string member = path.StartsWith('$') ? path[1..].TrimStart('.') : path;
        string[] missing = MissingMembers(text);

        foreach (string name in missing)
        {
            errors[member.Length == 0 ? name : member + "." + name] = ["This member is required."];
        }

        if (missing.Length == 0)
        {
            errors[member.Length == 0 ? Body : member] = [Sentence(text)];
        }
    }

    /// <summary>The names in the text about required members, or none when it is a different text.</summary>
    private static string[] MissingMembers(string text)
    {
        // The name of the .NET type is in quotation marks too, but before the colon.
        int names = text.LastIndexOf(':');

        return names > 0 && text.StartsWith("JSON deserialization for type '", StringComparison.Ordinal)
            ? [.. QuotedName().Matches(text[names..]).Select(static name => name.Groups[1].Value)]
            : [];
    }

    /// <summary>What to tell the client. The fixed start of a text decides, because its rest can have a name of the client.</summary>
    private static string Sentence(string text) =>
        OwnSentences.Any(start => text.StartsWith(start, StringComparison.Ordinal)) ? text
        : text.StartsWith("The JSON property '", StringComparison.Ordinal)
            ? "This member does not exist. The names of all members are in snake_case."
        : text.StartsWith("The JSON value could not be converted to ", StringComparison.Ordinal)
            ? "The value does not have the correct type or form."
        : text.StartsWith("Duplicate propert", StringComparison.Ordinal)
            ? "This member is in the body more than once."
        : "The body is not valid JSON.";

    [GeneratedRegex("'([^']+)'")]
    private static partial Regex QuotedName();
}
