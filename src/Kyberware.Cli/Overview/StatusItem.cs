using System.Text.Json.Serialization;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Overview;

/// <summary>
/// One item of <c>kyberware status</c>: a setup step or a health check, with what it says and the
/// commands that move it on. Serialized as
/// <c>{"id","state","summary","next"?,"then"?:[…],"or"?,"optional","dns_record"?}</c>; members without a
/// value are left out. <see cref="StatusItemView.ToChecklist(StatusItem)"/> turns it into a checklist
/// line for the table.
/// </summary>
/// <remarks>
/// The commands in <see cref="Next"/>, <see cref="Then"/> and <see cref="Or"/> are the values to copy,
/// so they carry no backticks; placeholders such as <c>&lt;host&gt;</c> stand where the user fills in a
/// value.
/// </remarks>
internal sealed record StatusItem
{
    /// <summary>The text of an item whose data the server does not offer (404), for example an older server.</summary>
    public const string NotReportedText = "this server does not report them";

    /// <summary>What the text of an <see cref="StatusState.Unknown"/> item starts with.</summary>
    public const string CouldNotBeReadPrefix = "could not be read: ";

    /// <summary>
    /// What the texts of an optional step start with, except an <see cref="StatusState.Unknown"/> or
    /// <see cref="StatusState.Ok"/> one.
    /// </summary>
    public const string OptionalPrefix = "optional · ";

    /// <summary>The id of the item, for example <c>dns_check</c> or <c>api_keys</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The state of the item.</summary>
    public required StatusState State { get; init; }

    /// <summary>What the item says, for example <c>waiting for the TXT record</c>; plain text.</summary>
    public required string Summary { get; init; }

    /// <summary>The command to run next, or <see langword="null"/>.</summary>
    public string? Next { get; init; }

    /// <summary>
    /// The commands to run after <see cref="Next"/> (or after publishing the DNS record), in order;
    /// <see langword="null"/> for none.
    /// </summary>
    public IReadOnlyList<string>? Then { get; init; }

    /// <summary>A command to run instead of <see cref="Next"/>, or <see langword="null"/>.</summary>
    public string? Or { get; init; }

    /// <summary>Whether the setup step is optional (the SDK key); always written.</summary>
    public bool Optional { get; init; }

    /// <summary>The DNS ownership record to publish, or <see langword="null"/>.</summary>
    public DnsRecord? DnsRecord { get; init; }

    /// <summary>
    /// The label the table shows, for example <c>DNS check</c>; not serialized. (Not marked
    /// <see langword="required"/>: the serializer refuses a required member it ignores.)
    /// </summary>
    [JsonIgnore]
    public string Label { get; init; } = string.Empty;

    /// <summary>
    /// The text of an <see cref="StatusState.Unknown"/> item: <c>could not be read: </c> and the first
    /// line of the translated message of the server's answer.
    /// </summary>
    /// <param name="error">The answer, usually a <see cref="KyberwareApiException"/>.</param>
    /// <returns>For example <c>could not be read: The Kyberware server failed while handling the request.</c></returns>
    public static string CouldNotBeRead(Exception? error)
    {
        string message = error switch
        {
            KyberwareApiException answer => ProblemTranslator.Translate(answer).Message,
            null => "the server answered with an error.",
            _ => error.Message,
        };
        return CouldNotBeReadPrefix + TerminalText.SplitLines(message)[0];
    }

    /// <summary>
    /// The item for data that was not read: <see cref="StatusState.Unknown"/> with
    /// <see cref="CouldNotBeRead"/> after another error than 403 or 404, otherwise
    /// <see cref="StatusState.NotVisible"/> with <see cref="NotReportedText"/> after a 404 and
    /// <paramref name="forbiddenText"/> after a 403 (both after <see cref="OptionalPrefix"/> for an
    /// optional step).
    /// </summary>
    /// <typeparam name="T">The data the readout was for.</typeparam>
    /// <param name="id">The id of the item.</param>
    /// <param name="label">The label of the item.</param>
    /// <param name="readout">The readout that was not read.</param>
    /// <param name="forbiddenText">What the item says when the key may not read the data.</param>
    /// <param name="optional">Whether the item is an optional setup step.</param>
    /// <returns>The item.</returns>
    public static StatusItem NotRead<T>(string id, string label, Readout<T> readout, string forbiddenText, bool optional = false)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(readout);
        ArgumentNullException.ThrowIfNull(forbiddenText);

        if (readout.State == ReadoutState.Failed)
        {
            return new StatusItem
            {
                Id = id,
                Label = label,
                State = StatusState.Unknown,
                Summary = CouldNotBeRead(readout.Error),
                Optional = optional,
            };
        }

        string text = readout.IsNotReported ? NotReportedText : forbiddenText;
        return new StatusItem
        {
            Id = id,
            Label = label,
            State = StatusState.NotVisible,
            Summary = optional ? OptionalPrefix + text : text,
            Optional = optional,
        };
    }
}
