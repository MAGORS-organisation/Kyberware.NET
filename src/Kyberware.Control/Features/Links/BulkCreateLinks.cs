using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Links;

/// <summary>
/// <c>POST /api/v1/links/bulk</c> — a streamed batch of at least ten thousand links.
/// </summary>
/// <remarks>
/// <para>
/// The request is newline delimited JSON and so is the response, which is the whole design. A ten
/// thousand row batch as a single JSON array would have to be parsed whole before the first row
/// could be created, and buffered whole before the first result could be returned; the client would
/// wait minutes with no idea whether row 4 000 succeeded. Line by line, the client sees the outcome
/// of row 4 000 the moment it happens, and neither side ever holds more than one row.
/// </para>
/// <para>
/// One bad row does not fail the batch. Each line is answered on its own with either the created
/// link or the problem type that stopped it, using exactly the same validation the single-link
/// endpoint runs — a rule that only the single-link path enforced would be a rule this endpoint
/// could be used to bypass, and a bulk import is precisely how somebody would try.
/// </para>
/// <para>
/// Concurrency is bounded to two batches per tenant by the <c>kyberware-bulk</c> limiter, the row count
/// by <c>Kyberware:Control:BulkMaxRows</c>, a row by <see cref="MaxLineLength"/>, and the body by
/// <see cref="MaxBodyBytes"/>. A blank line does not count as a row, and the rest of a row that is too long is read too.
/// </para>
/// </remarks>
public static class BulkCreateLinks
{
    /// <summary>Media type of a newline delimited JSON stream.</summary>
    public const string ContentType = "application/x-ndjson";

    /// <summary>How many result lines are written before the response is flushed.</summary>
    private const int FlushEvery = 50;

    /// <summary>Longest single line accepted, so one malformed row cannot exhaust memory.</summary>
    internal const int MaxLineLength = 256 * 1024;

    /// <summary>The most bytes of the body.</summary>
    internal const int MaxBodyBytes = 64 * 1024 * 1024;

    /// <summary>Streams a batch of link creations.</summary>
    /// <param name="http">The request, which is read and written as it is processed.</param>
    /// <param name="writer">Validation, slug allocation and the write itself.</param>
    /// <param name="presenter">Builds the short URL of each created link.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the edge's negative cache entries for the hosts touched.</param>
    /// <param name="idempotency">Replay store for the <c>Idempotency-Key</c> header.</param>
    /// <param name="jsonOptions">
    /// The HTTP serializer options, so a row in a batch is read exactly as the same body would be on
    /// the single-link route.
    /// </param>
    /// <param name="controlOptions">Control-plane options, for the row cap.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A streamed result; the response has already been written when it completes.</returns>
    public static async Task<IResult> HandleAsync(
        HttpContext http,
        LinkWriteService writer,
        LinkPresentation presenter,
        AuditLogWriter audit,
        EdgeCaches cache,
        IdempotencyStore idempotency,
        IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> jsonOptions,
        IOptions<KyberwareControlOptions> controlOptions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(presenter);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(idempotency);
        ArgumentNullException.ThrowIfNull(jsonOptions);
        ArgumentNullException.ThrowIfNull(controlOptions);

        // At its limit, the server closes the connection at once, and a client that still sends loses the answer. So LimitedBody ends
        // the import before that. LimitedBody does not see the frames of the chunks: a chunk of one byte has six with its frame, and
        // an extension can be without an end.
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } server)
        {
            server.MaxRequestBodySize = 6L * MaxBodyBytes;
        }

        if (http.Request.ContentLength > MaxBodyBytes)
        {
            return KyberwareProblem.ForStatus(StatusCodes.Status413PayloadTooLarge);
        }

        KyberwareCaller caller = http.RequireKyberwareCaller();
        JsonSerializerOptions json = jsonOptions.Value.SerializerOptions;
        int maxRows = controlOptions.Value.BulkMaxRows;

        BulkReservation reservation =
            await ReserveAsync(http, idempotency, cancellationToken);

        if (reservation.Replay is not null)
        {
            if (reservation.IsStoredAnswer)
            {
                http.Response.Headers[IdempotencyFilter.ReplayedHeaderName] = "true";
            }

            return reservation.Replay;
        }

        http.Response.ContentType = ContentType;
        http.Response.StatusCode = StatusCodes.Status200OK;

        int created = 0;
        int failed = 0;
        int line = 0;
        bool isAtALimit = false;
        HashSet<string> hosts = new(StringComparer.Ordinal);
        BoundedLineState lineState = new();
        await using LimitedBody body = new(http.Request.Body, MaxBodyBytes);

        using StreamReader reader = new(
            body,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 8192,
            leaveOpen: true);

        try
        {
            while (true)
            {
                BoundedLine? next = await ReadBoundedLineAsync(reader, lineState, MaxLineLength, cancellationToken);

                // The limit can divide a row, so this row is not complete, although its JSON can be valid.
                if (body.IsTooLarge && next is not { HasEnd: true })
                {
                    await WriteLineAsync(
                        http,
                        json,
                        new BulkLinkResult
                        {
                            Ok = false,
                            Error = ProblemCodes.PayloadTooLarge,
                            Detail = $"The body is larger than {MaxBodyBytes / (1024 * 1024)} MiB, so the import ends here. "
                                + "The short links of the rows before this line exist. Send the other rows in a new import with a "
                                + "new Idempotency-Key.",
                        },
                        cancellationToken);

                    failed++;
                    isAtALimit = true;
                    break;
                }

                if (next is not BoundedLine entry)
                {
                    break;
                }

                if (!entry.TooLong && string.IsNullOrWhiteSpace(entry.Text))
                {
                    continue;
                }

                line++;

                if (line > maxRows)
                {
                    await WriteLineAsync(
                        http,
                        json,
                        new BulkLinkResult
                        {
                            Ok = false,
                            Error = ProblemCodes.PayloadTooLarge,
                            Detail = string.Create(
                                CultureInfo.InvariantCulture,
                                $"The batch exceeds the maximum of {maxRows} rows. "
                                + $"Everything up to that row was created; split the remainder into "
                                + $"another batch."),
                        },
                        cancellationToken);

                    failed++;
                    isAtALimit = true;
                    break;
                }

                if (entry.TooLong)
                {
                    await WriteLineAsync(
                        http,
                        json,
                        new BulkLinkResult
                        {
                            Ok = false,
                            Error = ProblemCodes.ValidationFailed,
                            Detail = "The row is too large to be a link definition.",
                        },
                        cancellationToken);

                    failed++;
                    continue;
                }

                string raw = entry.Text;

                BulkLinkItem? item;

                try
                {
                    item = JsonSerializer.Deserialize<BulkLinkItem>(raw, json);
                }
                catch (JsonException exception)
                {
                    await WriteLineAsync(
                        http,
                        json,
                        new BulkLinkResult
                        {
                            Ref = ReferenceOf(raw),
                            Ok = false,
                            Error = ProblemCodes.ValidationFailed,
                            Detail = BodyErrors.Describe(exception),
                        },
                        cancellationToken);

                    failed++;
                    continue;
                }

                if (item?.Link is null)
                {
                    await WriteLineAsync(
                        http,
                        json,
                        new BulkLinkResult
                        {
                            Ref = item?.Ref,
                            Ok = false,
                            Error = ProblemCodes.ValidationFailed,
                            Detail = "The row carries no link definition.",
                        },
                        cancellationToken);

                    failed++;
                    continue;
                }

                LinkWriteOutcome outcome =
                    await writer.CreateAsync(item.Link, caller, cancellationToken);

                if (outcome.Succeeded)
                {
                    Link createdLink = outcome.Link!;
                    string host = outcome.Host!;
                    hosts.Add(host);
                    created++;

                    await WriteLineAsync(
                        http,
                        json,
                        new BulkLinkResult
                        {
                            Ref = item.Ref,
                            Ok = true,
                            Id = createdLink.Id.ToString(CultureInfo.InvariantCulture),
                            ShortUrl = presenter.ShortUrl(host, createdLink.Slug),
                        },
                        cancellationToken);
                }
                else
                {
                    failed++;

                    await WriteLineAsync(
                        http,
                        json,
                        LinkWriteProblem.ToBulkLine(item.Ref, outcome),
                        cancellationToken);
                }

                if ((created + failed) % FlushEvery == 0)
                {
                    await http.Response.Body.FlushAsync(cancellationToken);
                }
            }
        }
        catch
        {
            // The batch ended early: the client hung up, the body broke off, or the store failed part
            // way. Everything already written was created and the client saw it.
            // The reservation is released whatever the cause, so the same key can carry the retry
            // instead of answering "still in progress" until it expires, and the hosts that gained
            // links still drop the negative entries the edge may hold for them.
            await reservation.AbandonAsync(idempotency, CancellationToken.None);

            foreach (string host in hosts)
            {
                await cache.DropHostAsync(host);
            }

            throw;
        }

        // One invalidation per host rather than one per row. A batch of ten thousand links on one
        // domain would otherwise be ten thousand cache round trips, and the only thing a create has
        // to drop is the negative entry the edge may hold for a slug nobody had asked for yet.
        foreach (string host in hosts)
        {
            await cache.DropHostAsync(host);
        }

        // Detach post-batch audit and reservation completion from client cancellation so a late
        // disconnect cannot strand the idempotency key in progress.
        using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(15));

        // Every created link already has an entry of its own, stored with it. This one is about the
        // batch, whose state change is the answer that a repeat of its idempotency key gets.
        await audit.RecordAsync(
            token => reservation.CompleteAsync(idempotency, new() { Created = created, Failed = failed }, json, token),
            _ => AdministrativeAudit.Entry(
                caller,
                AuditActions.LinkBulkImported,
                AuditActions.LinkSubject,
                "batch",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["created"] = created.ToString(CultureInfo.InvariantCulture),
                    ["failed"] = failed.ToString(CultureInfo.InvariantCulture),
                    ["hosts"] = hosts.Count.ToString(CultureInfo.InvariantCulture),
                }),
            cleanup.Token);
        await http.Response.Body.FlushAsync(cancellationToken);

        if (isAtALimit)
        {
            await http.Response.CompleteAsync();
            await ReadToTheEndAsync(http.Request.Body, cancellationToken);
        }

        return Results.Empty;
    }

    /// <summary>
    /// Reads the rest of a body and drops it. Most clients read the answer only after they have sent everything, and the server itself
    /// closes the connection 5 seconds after the end of the answer.
    /// </summary>
    private static async Task ReadToTheEndAsync(Stream body, CancellationToken cancellationToken)
    {
        // The import has one of the two places of the tenant until the end. A client that sends nothing anymore must not keep it.
        using CancellationTokenSource silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        byte[] rest = new byte[8192];

        try
        {
            do
            {
                silence.CancelAfter(TimeSpan.FromSeconds(30));
            }
            while (await body.ReadAsync(rest, silence.Token) > 0);
        }
        catch (Exception end) when (end is IOException or OperationCanceledException)
        {
            // The client is gone or silent, or it sends more than the server permits. The answer is complete.
        }
    }

    /// <summary>A line of the body.</summary>
    /// <param name="Text">The line, or an empty text when it is too long.</param>
    /// <param name="TooLong">Whether it is too long.</param>
    /// <param name="HasEnd">Whether a line break ends it. The last line of a body can do without one.</param>
    private readonly record struct BoundedLine(string Text, bool TooLong, bool HasEnd);

    private sealed class BoundedLineState
    {
        public bool SkipLeadingLineFeed { get; set; }
    }

    /// <summary>
    /// Reads one line asynchronously without buffering more than <paramref name="maxLength"/>
    /// characters in memory; excess characters up to the next newline are discarded.
    /// </summary>
    private static async Task<BoundedLine?> ReadBoundedLineAsync(
        StreamReader reader,
        BoundedLineState state,
        int maxLength,
        CancellationToken cancellationToken)
    {
        StringBuilder builder = new();
        char[] chunk = new char[1];
        bool sawAny = false;
        bool tooLong = false;
        bool hasEnd = false;

        while (await reader.ReadAsync(chunk.AsMemory(0, 1), cancellationToken) > 0)
        {
            char ch = chunk[0];

            if (state.SkipLeadingLineFeed)
            {
                state.SkipLeadingLineFeed = false;
                if (ch == '\n')
                {
                    continue;
                }
            }

            sawAny = true;

            if (ch == '\n')
            {
                hasEnd = true;
                break;
            }

            if (ch == '\r')
            {
                state.SkipLeadingLineFeed = true;
                hasEnd = true;
                break;
            }

            if (builder.Length < maxLength)
            {
                builder.Append(ch);
            }
            else
            {
                tooLong = true;
            }
        }

        return sawAny ? new BoundedLine(tooLong ? string.Empty : builder.ToString(), tooLong, hasEnd) : null;
    }

    /// <summary>
    /// Reserves the <c>Idempotency-Key</c> of a streamed batch, or replays its summary.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="idempotency">The replay store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reservation, carrying a replay result when the key has been seen before.</returns>
    /// <remarks>
    /// <para>
    /// This is the one write in the control plane whose idempotency does not hash the request body.
    /// Hashing it would mean buffering ten thousand rows before the first one could be created, which
    /// is exactly what the streaming shape exists to avoid, and storing the response for replay would
    /// mean keeping ten thousand result lines in a column.
    /// </para>
    /// <para>
    /// What is stored instead is the summary — how many rows were created and how many failed — and a
    /// repeat of the same key is answered with it rather than importing the batch a second time. The
    /// guarantee is therefore weaker and precisely stated: a retry never duplicates the batch, and a
    /// caller that reuses one key for two <em>different</em> batches gets the first batch's summary
    /// rather than a conflict, because the engine has not read enough to tell them apart.
    /// </para>
    /// </remarks>
    private static async Task<BulkReservation> ReserveAsync(
        HttpContext http,
        IdempotencyStore idempotency,
        CancellationToken cancellationToken)
    {
        if (!IdempotencyFilter.TryReadKey(http.Request, out string key, out IResult? malformed))
        {
            return malformed is null ? BulkReservation.None : new BulkReservation(null, string.Empty, malformed);
        }

        const string endpoint = "POST /api/v1/links/bulk";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(endpoint));

        IdempotencyLookup lookup =
            await idempotency.BeginAsync(key, endpoint, hash, cancellationToken);

        return lookup.Outcome switch
        {
            IdempotencyOutcome.Replay => new BulkReservation(
                key,
                endpoint,
                Results.Content(
                    lookup.ResponseBody ?? "{}",
                    "application/json",
                    Encoding.UTF8,
                    lookup.ResponseStatus),
                IsStoredAnswer: true),

            IdempotencyOutcome.InProgress => new BulkReservation(
                key,
                endpoint,
                IdempotencyFilter.IdempotencyConflict(
                    ProblemReasons.InProgress,
                    "The first batch with this idempotency key has not finished.",
                    "An earlier batch carrying this Idempotency-Key is still being imported.")),

            IdempotencyOutcome.Conflict => new BulkReservation(
                key,
                endpoint,
                IdempotencyFilter.IdempotencyConflict(
                    ProblemReasons.DifferentRequest,
                    "The idempotency key has already been used.",
                    "This Idempotency-Key was used for a different request. Use a fresh key.")),

            IdempotencyOutcome.Proceed or _ => new BulkReservation(key, endpoint, null),
        };
    }

    /// <summary>
    /// The <c>ref</c> of a row that is not a valid item, for example because of an unknown member. With it, the client knows
    /// which row it has to correct.
    /// </summary>
    /// <param name="row">The text of the row.</param>
    /// <returns>The reference, or <see langword="null"/> when the row has none or is not JSON.</returns>
    private static string? ReferenceOf(string row)
    {
        try
        {
            using JsonDocument item = JsonDocument.Parse(row);

            return item.RootElement.ValueKind == JsonValueKind.Object
                && item.RootElement.TryGetProperty("ref", out JsonElement reference)
                && reference.ValueKind == JsonValueKind.String
                    ? reference.GetString()
                    : null;
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            // Not JSON, or a text with an incomplete character.
            return null;
        }
    }

    /// <summary>Writes one result line and its newline.</summary>
    /// <param name="http">The request being answered.</param>
    /// <param name="json">Serializer options shared with the rest of the API.</param>
    /// <param name="result">The line.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the line has been written.</returns>
    private static async Task WriteLineAsync(
        HttpContext http,
        JsonSerializerOptions json,
        BulkLinkResult result,
        CancellationToken cancellationToken)
    {
        await JsonSerializer.SerializeAsync(http.Response.Body, result, json, cancellationToken);
        await http.Response.Body.WriteAsync(NewLine, cancellationToken);
    }

    /// <summary>The single byte that separates two NDJSON records.</summary>
    private static ReadOnlyMemory<byte> NewLine { get; } = new([(byte)'\n']);

    /// <summary>The idempotency reservation held by a running batch.</summary>
    /// <param name="Key">The presented key, or <see langword="null"/> when none was.</param>
    /// <param name="Endpoint">The route the key was reserved against.</param>
    /// <param name="Replay">A result to return instead of running, when the key has been seen or is not valid.</param>
    /// <param name="IsStoredAnswer">Whether <paramref name="Replay"/> is the stored summary, and not a refusal.</param>
    private sealed record BulkReservation(string? Key, string Endpoint, IResult? Replay, bool IsStoredAnswer = false)
    {
        /// <summary>A batch that carries no idempotency key.</summary>
        internal static BulkReservation None { get; } = new(null, string.Empty, null);

        /// <summary>Stores the summary of a finished batch.</summary>
        /// <param name="store">The replay store.</param>
        /// <param name="summary">How many links were created, and how many rows failed.</param>
        /// <param name="json">Serializer options shared with the rest of the API.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The number of rows written: none without an idempotency key.</returns>
        internal async Task<int> CompleteAsync(
            IdempotencyStore store,
            BulkImportSummary summary,
            JsonSerializerOptions json,
            CancellationToken cancellationToken)
        {
            if (Key is null)
            {
                return 0;
            }

            return await store.CompleteAsync(
                Key,
                Endpoint,
                StatusCodes.Status200OK,
                JsonSerializer.Serialize(summary, json),
                cancellationToken);
        }

        /// <summary>Releases the reservation of a batch that did not finish.</summary>
        /// <param name="store">The replay store.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A task that completes when the reservation has been released.</returns>
        internal async Task AbandonAsync(IdempotencyStore store, CancellationToken cancellationToken)
        {
            if (Key is not null)
            {
                await store.AbandonAsync(Key, Endpoint, cancellationToken);
            }
        }
    }
}
