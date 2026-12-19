using System.Collections.ObjectModel;
using System.Text.Json;

namespace Kyberware.Cli.Http;

/// <summary>
/// An RFC 9457 problem document returned by the Kyberware server.
/// </summary>
/// <remarks>
/// <para>
/// Parsing is tolerant on purpose: Kyberware's own problem documents, the framework documents that
/// the server's authentication pipeline writes for 401 and 403 (whose <c>type</c> is an RFC 9110 URI),
/// and plain JSON error bodies all produce a value. Members of the wrong JSON kind are treated as
/// absent instead of failing the whole document.
/// </para>
/// <para>
/// The server's extension members are kept: <c>trace_id</c> (or the framework's <c>traceId</c>) in
/// <see cref="TraceId"/>, <c>errors</c> in <see cref="Errors"/>, and every other member, such as
/// <c>reason</c>, <c>issued_id</c>, <c>issued_prefix</c>, <c>can_reissue</c> and <c>instance</c>, in
/// <see cref="Extensions"/> under its JSON name.
/// </para>
/// </remarks>
internal sealed record ApiProblem
{
    /// <summary>Largest nesting depth accepted in a problem document.</summary>
    private const int MaxDepth = 32;

    /// <summary>Options for reading a problem document: strict JSON with the product's depth limit.</summary>
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = MaxDepth,
    };

    /// <summary>The problem type URI to branch on, or <see langword="null"/> when the document has none.</summary>
    public string? Type { get; init; }

    /// <summary>Short human readable summary. Not stable between server versions.</summary>
    public string? Title { get; init; }

    /// <summary>The HTTP status the server put in the document, when present.</summary>
    public int? Status { get; init; }

    /// <summary>Explanation of this occurrence of the problem.</summary>
    public string? Detail { get; init; }

    /// <summary>The server's trace identifier (<c>trace_id</c>, or the framework's <c>traceId</c>).</summary>
    public string? TraceId { get; init; }

    /// <summary>
    /// Field errors of a validation failure: field path, query name or header name mapped to its
    /// messages. Empty when the document carries none.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Errors { get; init; } =
        ReadOnlyDictionary<string, IReadOnlyList<string>>.Empty;

    /// <summary>
    /// Every other member of the document under its JSON name, for example <c>reason</c>,
    /// <c>issued_id</c> and <c>issued_prefix</c>. Empty when there are none.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> Extensions { get; init; } =
        ReadOnlyDictionary<string, JsonElement>.Empty;

    /// <summary>
    /// Returns the string value of an extension member, or <see langword="null"/> when it is absent or
    /// not a JSON string.
    /// </summary>
    /// <param name="name">The JSON name of the member, for example <c>reason</c>.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    public string? GetExtensionString(string name) =>
        Extensions.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// Returns the boolean value of an extension member, or <see langword="null"/> when it is absent or
    /// not a JSON boolean.
    /// </summary>
    /// <param name="name">The JSON name of the member, for example <c>can_reissue</c>.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    public bool? GetExtensionBoolean(string name) =>
        Extensions.TryGetValue(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    /// <summary>
    /// Reads a problem document from a response body.
    /// </summary>
    /// <param name="body">The UTF-8 response body.</param>
    /// <returns>
    /// The problem, or <see langword="null"/> when the body is empty, is not valid JSON or is not a
    /// JSON object.
    /// </returns>
    public static ApiProblem? TryParse(ReadOnlyMemory<byte> body)
    {
        if (body.Span.StartsWith(Utf8ByteOrderMark))
        {
            body = body[Utf8ByteOrderMark.Length..];
        }

        if (IsBlank(body.Span))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body, DocumentOptions);
            return FromElement(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a problem document from a response body held as text.
    /// </summary>
    /// <param name="body">The response body.</param>
    /// <returns>
    /// The problem, or <see langword="null"/> when the body is empty, is not valid JSON or is not a
    /// JSON object.
    /// </returns>
    public static ApiProblem? TryParse(string? body) =>
        string.IsNullOrWhiteSpace(body) ? null : TryParse(System.Text.Encoding.UTF8.GetBytes(body));

    /// <summary>Builds the problem from the root element of a parsed document.</summary>
    /// <param name="root">The root element.</param>
    /// <returns>The problem, or <see langword="null"/> when the root is not an object.</returns>
    private static ApiProblem? FromElement(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? type = null;
        string? title = null;
        int? status = null;
        string? detail = null;
        string? snakeTraceId = null;
        string? camelTraceId = null;
        Dictionary<string, IReadOnlyList<string>>? errors = null;
        Dictionary<string, JsonElement> extensions = new(StringComparer.Ordinal);

        foreach (JsonProperty property in root.EnumerateObject())
        {
            JsonElement value = property.Value;
            switch (property.Name)
            {
                case "type":
                    type = AsString(value);
                    break;
                case "title":
                    title = AsString(value);
                    break;
                case "status":
                    status = value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;
                    break;
                case "detail":
                    detail = AsString(value);
                    break;
                case "trace_id":
                    snakeTraceId = AsString(value);
                    break;
                case "traceId":
                    camelTraceId = AsString(value);
                    break;
                case "errors" when value.ValueKind == JsonValueKind.Object:
                    errors = ReadErrors(value);
                    break;
                default:
                    extensions[property.Name] = value.Clone();
                    break;
            }
        }

        return new ApiProblem
        {
            Type = type,
            Title = title,
            Status = status,
            Detail = detail,
            TraceId = snakeTraceId ?? camelTraceId,
            // The dictionaries were built for this value alone and are handed over as read-only views.
            Errors = errors is { Count: > 0 } ? errors : ReadOnlyDictionary<string, IReadOnlyList<string>>.Empty,
            Extensions = extensions.Count > 0 ? extensions : ReadOnlyDictionary<string, JsonElement>.Empty,
        };
    }

    /// <summary>
    /// Reads the <c>errors</c> member: an object mapping a name to an array of messages. A single
    /// string instead of an array is accepted as one message; other values are kept as their JSON text.
    /// </summary>
    /// <param name="errors">The <c>errors</c> object.</param>
    /// <returns>The field errors in document order.</returns>
    private static Dictionary<string, IReadOnlyList<string>> ReadErrors(JsonElement errors)
    {
        Dictionary<string, IReadOnlyList<string>> result = new(StringComparer.Ordinal);
        foreach (JsonProperty field in errors.EnumerateObject())
        {
            List<string> messages = [];
            if (field.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in field.Value.EnumerateArray())
                {
                    AddMessage(messages, item);
                }
            }
            else
            {
                AddMessage(messages, field.Value);
            }

            if (messages.Count > 0)
            {
                result[field.Name] = messages.AsReadOnly();
            }
        }

        return result;
    }

    /// <summary>Adds one error message, skipping <c>null</c> and blank strings.</summary>
    /// <param name="messages">The list to add to.</param>
    /// <param name="item">The JSON value of the message.</param>
    private static void AddMessage(List<string> messages, JsonElement item)
    {
        switch (item.ValueKind)
        {
            case JsonValueKind.String:
                string? text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    messages.Add(text);
                }

                break;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                break;
            default:
                messages.Add(item.GetRawText());
                break;
        }
    }

    /// <summary>Returns the value of a JSON string, or <see langword="null"/> for any other kind.</summary>
    /// <param name="value">The JSON value.</param>
    /// <returns>The string, or <see langword="null"/>.</returns>
    private static string? AsString(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The UTF-8 byte order mark, which a JSON reader does not accept.</summary>
    private static ReadOnlySpan<byte> Utf8ByteOrderMark => [0xEF, 0xBB, 0xBF];

    /// <summary>Whether a body holds nothing but JSON whitespace.</summary>
    /// <param name="body">The body.</param>
    /// <returns><see langword="true"/> when the body is empty or blank.</returns>
    private static bool IsBlank(ReadOnlySpan<byte> body)
    {
        foreach (byte b in body)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return false;
            }
        }

        return true;
    }
}
