using System.Globalization;
using System.Text.Json.Nodes;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// One row of an import while it is worked on: where it came from, the link it describes as the
/// members of a <c>CreateLinkRequest</c>, the NDJSON line sent for it and what became of it.
/// </summary>
internal sealed class ImportRow
{
    /// <summary>Creates a row.</summary>
    /// <param name="number">The row number: the line of an NDJSON file, the record of a CSV file.</param>
    public ImportRow(int number)
    {
        Number = number;
        Ref = AutomaticRef(number);
    }

    /// <summary>The row number: the line of an NDJSON file, the record of a CSV file (the header is 1).</summary>
    public int Number { get; }

    /// <summary>The row's own <c>ref</c>, or <c>row-&lt;n&gt;</c>.</summary>
    public string Ref { get; set; }

    /// <summary>
    /// The members of the link to create, by their wire names; <see langword="null"/> when the row
    /// could not be read.
    /// </summary>
    public JsonObject? Link { get; set; }

    /// <summary>The <c>domain</c> column of a CSV row (a host or an id), resolved before sending.</summary>
    public string? DomainReference { get; set; }

    /// <summary>The <c>template</c> column of a CSV row (a name or an id), resolved before sending.</summary>
    public string? TemplateReference { get; set; }

    /// <summary>
    /// The status, one of the constants of <see cref="ImportRowResult"/>; <see langword="null"/> while the
    /// row still waits to be checked or sent.
    /// </summary>
    public string? Status { get; set; }

    /// <summary>The id of the created link.</summary>
    public string? Id { get; set; }

    /// <summary>The short URL of the created link.</summary>
    public string? ShortUrl { get; set; }

    /// <summary>The problem type URI of a refused row, or <see cref="ImportRowResult.LocalError"/>.</summary>
    public string? Error { get; set; }

    /// <summary>Why the row was refused, or what is known about it.</summary>
    public string? Detail { get; set; }

    /// <summary>
    /// What the user should know about a link that exists or can be created, for example the values that have no
    /// place in it. The result of such a row shows it after the <see cref="Detail"/>.
    /// </summary>
    public string? Note { get; set; }

    /// <summary>Whether an earlier import sent the row and got no result, so that its link may exist.</summary>
    public bool MayExist { get; set; }

    /// <summary>The compact NDJSON line sent for the row: <c>{"ref":…,"link":{…}}</c>.</summary>
    public string? Line { get; set; }

    /// <summary>
    /// The earliest instant the row can have been created: the <c>Date</c> of the answer to its batch,
    /// else the local clock when the batch was sent.
    /// </summary>
    public DateTimeOffset? SentAt { get; set; }

    /// <summary>Whether the row still waits to be checked or sent.</summary>
    public bool IsPending => Status is null;

    /// <summary>The custom slug of the row, or <see langword="null"/> when the server generates one.</summary>
    public string? CustomSlug => StringMember("slug") is { } slug && !string.IsNullOrWhiteSpace(slug) ? slug : null;

    /// <summary>The domain id of the row, or <see langword="null"/> when it has none that reads as an id.</summary>
    public Guid? DomainId => Guid.TryParse(StringMember("domain_id"), out Guid id) ? id : null;

    /// <summary>The <c>ref</c> a row without one gets: <c>row-&lt;n&gt;</c>.</summary>
    /// <param name="number">The row number.</param>
    /// <returns>The ref.</returns>
    public static string AutomaticRef(int number) => "row-" + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Marks the row as refused by a local check.</summary>
    /// <param name="detail">Why.</param>
    public void MarkInvalid(string detail) => Settle(ImportRowResult.Invalid, ImportRowResult.LocalError, detail);

    /// <summary>Marks the row as sent without a result.</summary>
    /// <param name="detail">What happened.</param>
    public void MarkUnknown(string detail) => Settle(ImportRowResult.Unknown, null, detail);

    /// <summary>Marks the row as not sent.</summary>
    /// <param name="detail">Why.</param>
    public void MarkNotSent(string detail) => Settle(ImportRowResult.NotSent, null, detail);

    /// <summary>Marks the row as refused by the server.</summary>
    /// <param name="error">The problem type URI, or <see langword="null"/> when the server named none.</param>
    /// <param name="detail">The server's explanation, or <see langword="null"/>.</param>
    public void MarkFailed(string? error, string? detail) => Settle(ImportRowResult.Failed, error, detail);

    /// <summary>Records a created link.</summary>
    /// <param name="id">The id of the link.</param>
    /// <param name="shortUrl">The short URL of the link.</param>
    /// <param name="detail">A note, or <see langword="null"/>.</param>
    public void MarkCreated(string? id, string? shortUrl, string? detail = null)
    {
        Settle(ImportRowResult.Created, null, detail);
        Id = id;
        ShortUrl = shortUrl;
    }

    /// <summary>Records a link that an earlier import created, so that the row is not sent again.</summary>
    /// <param name="id">The id of the link.</param>
    /// <param name="shortUrl">The short URL of the link.</param>
    /// <param name="detail">What is known about the link, or <see langword="null"/>.</param>
    public void MarkSkipped(string? id, string? shortUrl, string? detail)
    {
        Settle(ImportRowResult.Skipped, null, detail);
        Id = id;
        ShortUrl = shortUrl;
    }

    /// <summary>The result of the row; a row that was never settled counts as not sent.</summary>
    /// <returns>The result.</returns>
    public ImportRowResult ToResult() =>
        new()
        {
            Row = Number,
            Ref = Ref,
            Status = Status ?? ImportRowResult.NotSent,
            Id = Id,
            ShortUrl = ShortUrl,
            Error = Error,
            Detail = Note is not null && Status is ImportRowResult.Created or ImportRowResult.Skipped or ImportRowResult.Valid
                ? string.Join(' ', new[] { Detail, Note }.OfType<string>())
                : Detail,
        };

    /// <summary>Sets the status, the error and the detail, and forgets an earlier id.</summary>
    /// <param name="status">The status.</param>
    /// <param name="error">The error, or <see langword="null"/>.</param>
    /// <param name="detail">The detail, or <see langword="null"/>.</param>
    private void Settle(string status, string? error, string? detail)
    {
        Status = status;
        Error = error;
        Detail = detail;
        Id = null;
        ShortUrl = null;
    }

    /// <summary>A string member of the link.</summary>
    /// <param name="name">The wire name.</param>
    /// <returns>The value, or <see langword="null"/> when it is absent or not a string.</returns>
    private string? StringMember(string name) =>
        Link is not null
        && Link.TryGetPropertyValue(name, out JsonNode? node)
        && node is JsonValue value
        && value.TryGetValue(out string? text)
            ? text
            : null;
}
