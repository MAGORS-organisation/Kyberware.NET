using System.Text.Encodings.Web;
using System.Text.Json;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Output;

/// <summary>
/// The JSON the CLI prints: the API wire format of <see cref="KyberwareJson.Default"/> (snake_case
/// names, enums as snake_case strings, <see langword="null"/> members omitted), indented for reading.
/// </summary>
internal static class OutputJson
{
    /// <summary>
    /// A copy of <see cref="KyberwareJson.Default"/>, created once, that indents with two spaces and
    /// ends lines with <c>\n</c> on every operating system.
    /// </summary>
    /// <remarks>
    /// The output goes to a terminal or a pipe, never into an HTML page, so the relaxed encoder keeps
    /// characters such as <c>&amp;</c> in URLs and non-ASCII letters readable instead of writing them
    /// as <c>\u0026</c>. Quotes, backslashes and control characters are still escaped.
    /// </remarks>
    public static JsonSerializerOptions Indented { get; } = new(KyberwareJson.Default)
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Serializes a value as indented JSON, without a trailing line break.</summary>
    /// <typeparam name="T">The declared type of the value.</typeparam>
    /// <param name="value">The value to serialize.</param>
    /// <returns>The JSON text.</returns>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Indented);

    /// <summary>
    /// Serializes a value into a <see cref="JsonElement"/> in the wire format, the input of the YAML,
    /// CSV and table renderings of an arbitrary object.
    /// </summary>
    /// <typeparam name="T">The declared type of the value.</typeparam>
    /// <param name="value">The value to serialize.</param>
    /// <returns>The value as a JSON element.</returns>
    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, KyberwareJson.Default);
}
