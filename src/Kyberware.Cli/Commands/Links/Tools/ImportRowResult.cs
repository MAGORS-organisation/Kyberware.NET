namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// The result of one row of <c>kyberware links import</c>: a line of the report, an item of the JSON
/// and YAML document and a record of the CSV format.
/// </summary>
/// <remarks>
/// A report is read back by <c>--resume</c>, so the members and the status names are a file format:
/// <c>row</c>, <c>ref</c>, <c>status</c>, <c>id</c>, <c>short_url</c>, <c>error</c>, <c>detail</c>.
/// </remarks>
internal sealed record ImportRowResult
{
    /// <summary>The server created the link.</summary>
    public const string Created = "created";

    /// <summary>An earlier import created the link, so the row was not sent again.</summary>
    public const string Skipped = "skipped";

    /// <summary>The server refused the row.</summary>
    public const string Failed = "failed";

    /// <summary>The row did not pass the local checks and was not sent.</summary>
    public const string Invalid = "invalid";

    /// <summary>The row was sent, but no result came back: the link may exist.</summary>
    public const string Unknown = "unknown";

    /// <summary>The import stopped before the row was sent.</summary>
    public const string NotSent = "not_sent";

    /// <summary>A dry run found nothing wrong with the row.</summary>
    public const string Valid = "valid";

    /// <summary>The <see cref="Error"/> of a row refused by a local check rather than by the server.</summary>
    public const string LocalError = "local";

    /// <summary>The row number: the line of an NDJSON file, the record of a CSV file (the header is 1).</summary>
    public required int Row { get; init; }

    /// <summary>The row's <c>ref</c>, or <c>row-&lt;n&gt;</c> when it had none.</summary>
    public required string Ref { get; init; }

    /// <summary>One of the status constants of this type.</summary>
    public required string Status { get; init; }

    /// <summary>The id of the created link.</summary>
    public string? Id { get; init; }

    /// <summary>The short URL of the created link.</summary>
    public string? ShortUrl { get; init; }

    /// <summary>The problem type URI of a refused row, or <see cref="LocalError"/>.</summary>
    public string? Error { get; init; }

    /// <summary>Why the row was refused, or what is known about it.</summary>
    public string? Detail { get; init; }

    /// <summary>Whether a value is one of the status names.</summary>
    /// <param name="status">The value.</param>
    /// <returns><see langword="true"/> for a status name of this type.</returns>
    public static bool IsStatus(string? status) =>
        status is Created or Skipped or Failed or Invalid or Unknown or NotSent or Valid;
}
