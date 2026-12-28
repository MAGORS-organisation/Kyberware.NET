using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Sends import rows to <c>POST /api/v1/links/bulk</c> in batches and records the result of every row.
/// </summary>
/// <remarks>
/// <para>
/// A batch holds at most the batch size of rows and <see cref="MaxBatchBytes"/>. Its body is the rows'
/// compact lines joined with <c>\n</c> plus a final <c>\n</c>, sent with a fresh <c>Idempotency-Key</c>.
/// Request lines are never blank, so the k-th result line belongs to the k-th row of the batch; a
/// result line that names another <c>ref</c> stops the import.
/// </para>
/// <para>
/// Before the answer streams, a 429 (another import runs) and a 409 <c>idempotency-conflict</c> (an
/// attempt with the same key still runs) are tried again with the same key and body, in a new request,
/// up to <see cref="MaxAttempts"/> attempts. Any other refusal stops the import with the batch not sent.
/// A row-cap line (no <c>ref</c>, <c>payload-too-large</c>) means the server stopped at its row limit: the
/// rows from there on go into the next batch with a new key, and later batches use the accepted count.
/// </para>
/// <para>
/// Rows are never sent again blindly: when the answer ends early, breaks off, cannot be read, or never
/// came, the rows without a result are <see cref="ImportRowResult.Unknown"/>, because the server may
/// have created them, and a row with a generated slug would be created twice.
/// </para>
/// <para>
/// After the last result, or after a row-cap line, the rest of the answer is read to its end before the
/// connection is let go: the server finishes the batch (cache invalidation, audit entry, idempotency
/// record) after its last line, and closing the connection early would cancel that work.
/// </para>
/// </remarks>
internal sealed class BulkImporter
{
    /// <summary>The largest body of one batch.</summary>
    public const long MaxBatchBytes = 8L * 1024 * 1024;

    /// <summary>The most attempts of one batch before its answer streams.</summary>
    public const int MaxAttempts = 3;

    /// <summary>The detail of a row that was not sent because the import stopped.</summary>
    public const string NotSentDetail = "The import stopped before this row was sent.";

    /// <summary>The wait after a 429 without <c>Retry-After</c>.</summary>
    public static readonly TimeSpan BusyWait = TimeSpan.FromSeconds(10);

    /// <summary>The longest wait after a 429.</summary>
    public static readonly TimeSpan MaxBusyWait = TimeSpan.FromSeconds(60);

    /// <summary>The wait after a 409 <c>idempotency-conflict</c>.</summary>
    public static readonly TimeSpan InProgressWait = TimeSpan.FromSeconds(5);

    /// <summary>The longest wait for the end of an answer after its last result.</summary>
    public static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The media type of the request and of a streamed answer.</summary>
    private const string NdjsonMediaType = "application/x-ndjson";

    /// <summary>The media type of the summary of a finished batch replayed for its key.</summary>
    private const string JsonMediaType = "application/json";

    /// <summary>The header that makes a batch safe to try again before it streams.</summary>
    private const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>The detail of a row sent without any answer.</summary>
    private const string NoAnswerDetail = "The server did not answer, so this row may have been created.";

    /// <summary>The detail of a row in flight when the import was cancelled.</summary>
    private const string CancelledDetail = "The import was cancelled while this row was sent, so it may have been created.";

    /// <summary>The detail of a row after the end of a short answer.</summary>
    private const string EndedDetail = "The server's answer ended before this row, so it may have been created.";

    /// <summary>The detail of a row after an answer broke off.</summary>
    private const string BrokenDetail = "The server's answer broke off before this row, so it may have been created.";

    /// <summary>The detail of a row from an unreadable answer line on.</summary>
    private const string UnreadableDetail = "The server's answer could not be read from this row on, so it may have been created.";

    /// <summary>The detail of a row from a result line for another row on.</summary>
    private const string MismatchDetail = "The server's answers did not line up with the rows sent, so this row may have been created.";

    /// <summary>UTF-8 without a byte order mark, strict when reading.</summary>
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>The context of the invocation, for waits, progress lines and the clock.</summary>
    private readonly CliContext _context;

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>The most rows of the next batch; lowered to the server's row cap when it shows one.</summary>
    private int _batchSize;

    /// <summary>Creates the importer.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="batchSize">The most rows per batch, from <c>--batch-size</c>.</param>
    public BulkImporter(CliContext context, KyberwareApiClient api, int batchSize)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        _context = context;
        _api = api;
        _batchSize = batchSize;
    }

    /// <summary>The most rows of the next batch.</summary>
    public int BatchSize => _batchSize;

    /// <summary>
    /// Sends the rows and records the result of each: <see cref="ImportRowResult.Created"/>,
    /// <see cref="ImportRowResult.Failed"/>, or, after a stop, <see cref="ImportRowResult.Unknown"/> and
    /// <see cref="ImportRowResult.NotSent"/>.
    /// </summary>
    /// <param name="rows">The rows to send, each with its <see cref="ImportRow.Line"/>, in input order.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>
    /// <see langword="null"/> when every batch was answered; otherwise why the import stopped, with the
    /// exit code of the cause (<see cref="ExitCodes.Cancelled"/> after Ctrl+C) and the original failure
    /// as its inner exception when there is one.
    /// </returns>
    public async Task<CliException?> SendAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);

        int[] sizes = rows.Select(row => Utf8.GetByteCount(row.Line ?? string.Empty) + 1).ToArray();
        int total = CountBatches(sizes, 0, _batchSize);
        int next = 0;
        int number = 0;
        while (next < rows.Count)
        {
            int count = BatchLength(sizes, next, _batchSize);
            number++;
            List<ImportRow> batch = [];
            for (int i = next; i < next + count; i++)
            {
                batch.Add(rows[i]);
            }

            int processed;
            try
            {
                processed = await SendBatchAsync(batch, number, cancellationToken);
            }
            catch (CliException stop)
            {
                MarkNotSent(rows, next);
                return stop;
            }

            int created = batch.Take(processed).Count(row => row.Status == ImportRowResult.Created);
            WriteProgress(string.Create(
                CultureInfo.InvariantCulture,
                $"Batch {number} of {total}: {Rows(processed)}, {created} created, {processed - created} failed."));

            next += processed;
            if (processed < count)
            {
                // The server's row cap: the rest of this batch goes into the next one.
                _batchSize = processed;
                total = number + CountBatches(sizes, next, _batchSize);
            }
        }

        return null;
    }

    /// <summary>"1 row" or "n rows".</summary>
    /// <param name="count">The number of rows.</param>
    /// <returns>The phrase.</returns>
    internal static string Rows(int count) =>
        count == 1 ? "1 row" : count.ToString(CultureInfo.InvariantCulture) + " rows";

    /// <summary>How many rows from a start fit one batch: at most the batch size and <see cref="MaxBatchBytes"/>, at least one.</summary>
    /// <param name="sizes">The bytes of each row's line with its line break.</param>
    /// <param name="start">The first row of the batch.</param>
    /// <param name="batchSize">The most rows of a batch.</param>
    /// <returns>The number of rows.</returns>
    private static int BatchLength(int[] sizes, int start, int batchSize)
    {
        int count = 0;
        long bytes = 0;
        while (start + count < sizes.Length && count < batchSize)
        {
            int size = sizes[start + count];
            if (count > 0 && bytes + size > MaxBatchBytes)
            {
                break;
            }

            bytes += size;
            count++;
        }

        return count;
    }

    /// <summary>How many batches the rows from a start take.</summary>
    /// <param name="sizes">The bytes of each row's line with its line break.</param>
    /// <param name="start">The first row.</param>
    /// <param name="batchSize">The most rows of a batch.</param>
    /// <returns>The number of batches.</returns>
    private static int CountBatches(int[] sizes, int start, int batchSize)
    {
        int batches = 0;
        for (int next = start; next < sizes.Length; next += BatchLength(sizes, next, batchSize))
        {
            batches++;
        }

        return batches;
    }

    /// <summary>Marks every row from a position on that has no result yet as not sent.</summary>
    /// <param name="rows">The rows.</param>
    /// <param name="start">The first row to look at.</param>
    private static void MarkNotSent(IReadOnlyList<ImportRow> rows, int start)
    {
        for (int i = start; i < rows.Count; i++)
        {
            if (rows[i].IsPending)
            {
                rows[i].MarkNotSent(NotSentDetail);
            }
        }
    }

    /// <summary>Marks the rows of a batch from a position on as having an unknown result.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="start">The first row without a result.</param>
    /// <param name="detail">What happened.</param>
    private static void MarkUnknown(List<ImportRow> batch, int start, string detail)
    {
        for (int i = start; i < batch.Count; i++)
        {
            batch[i].MarkUnknown(detail);
        }
    }

    /// <summary>The failure that reports Ctrl+C.</summary>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Cancelled"/>.</returns>
    private static CliException Cancelled() => new("The command was cancelled.", ExitCodes.Cancelled);

    /// <summary>Marks the rows from a position on as unknown and builds the failure that stops the import.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="start">The first row without a result.</param>
    /// <param name="reason">Why the import stops.</param>
    /// <param name="detail">The detail of each row without a result.</param>
    /// <param name="cause">The underlying failure, or <see langword="null"/>.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    private static CliException Stop(List<ImportRow> batch, int start, string reason, string detail, Exception? cause = null)
    {
        MarkUnknown(batch, start, detail);
        return new CliException(reason, ExitCodes.ServerError, null, cause);
    }

    /// <summary>The wait before another attempt after a refusal before streaming, or <see langword="null"/> for none.</summary>
    /// <param name="refused">The refusal.</param>
    /// <returns>The wait.</returns>
    private static TimeSpan? RetryWait(KyberwareApiException refused)
    {
        if (refused.StatusCode == (int)HttpStatusCode.TooManyRequests)
        {
            TimeSpan wait = refused.RetryAfter ?? BusyWait;
            return wait > MaxBusyWait ? MaxBusyWait : wait;
        }

        bool inProgress = refused.StatusCode == (int)HttpStatusCode.Conflict
            && string.Equals(refused.Problem?.Type, ProblemCodes.IdempotencyConflict, StringComparison.Ordinal);
        return inProgress ? InProgressWait : null;
    }

    /// <summary>A whole number of seconds for a message, rounded up.</summary>
    /// <param name="wait">The wait.</param>
    /// <returns>The seconds.</returns>
    private static string Seconds(TimeSpan wait) =>
        ((long)Math.Ceiling(Math.Max(wait.TotalSeconds, 0))).ToString(CultureInfo.InvariantCulture);

    /// <summary>Builds one attempt of a batch request.</summary>
    /// <param name="body">The batch body.</param>
    /// <param name="key">The idempotency key of the batch.</param>
    /// <returns>The request, relative to the server address; the caller disposes it.</returns>
    private static HttpRequestMessage CreateRequest(byte[] body, string key)
    {
        HttpRequestMessage request = new(HttpMethod.Post, new Uri(LinkApi.Bulk, UriKind.Relative));
        request.Content = CreateContent(body);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(NdjsonMediaType));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(JsonMediaType));
        request.Headers.Add(IdempotencyKeyHeader, key);
        return request;
    }

    /// <summary>Wraps the batch body in a new content object, so every attempt sends the same bytes in a request of its own.</summary>
    /// <param name="body">The batch body.</param>
    /// <returns>The content, with <c>Content-Type: application/x-ndjson</c>.</returns>
    private static ByteArrayContent CreateContent(byte[] body)
    {
        ByteArrayContent content = new(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(NdjsonMediaType);
        return content;
    }

    /// <summary>Whether a result line is the server's row cap rather than the result of a row.</summary>
    /// <param name="result">The result line.</param>
    /// <returns><see langword="true"/> for a line without <c>ref</c> whose error is <c>payload-too-large</c>.</returns>
    private static bool IsRowCap(BulkLinkResult result) =>
        result.Ref is null
        && !result.Ok
        && string.Equals(result.Error, ProblemCodes.PayloadTooLarge, StringComparison.Ordinal);

    /// <summary>Reads one result line.</summary>
    /// <param name="line">The line.</param>
    /// <returns>The result, or <see langword="null"/> when the line is not a result.</returns>
    private static BulkLinkResult? ParseResult(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<BulkLinkResult>(line, KyberwareJson.Default);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads the summary of an earlier batch: <c>created N, failed M</c>.</summary>
    /// <param name="body">The JSON answer.</param>
    /// <returns>The phrase, or <see langword="null"/> when the answer holds no summary.</returns>
    private static string? ReadSummary(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("created", out JsonElement created)
                && created.ValueKind == JsonValueKind.Number
                && created.TryGetInt64(out long createdCount)
                && root.TryGetProperty("failed", out JsonElement failed)
                && failed.ValueKind == JsonValueKind.Number
                && failed.TryGetInt64(out long failedCount))
            {
                return string.Create(CultureInfo.InvariantCulture, $"created {createdCount}, failed {failedCount}");
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes a progress line. When standard output cannot be written, for example because the disk is full, the line goes to
    /// standard error, and the import continues: the links of the earlier batches exist, and a second import would make them again.
    /// </summary>
    /// <param name="line">The line.</param>
    private void WriteProgress(string line)
    {
        try
        {
            _context.Output.Info(line);
        }
        catch (CliException)
        {
            _context.Output.Warning(line);
        }
    }

    /// <summary>Sends one batch, trying again before the answer streams when the server asks for it.</summary>
    /// <param name="batch">The rows of the batch.</param>
    /// <param name="number">The 1-based number of the batch, for messages.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>How many rows of the batch the server answered; fewer than the batch when it showed its row cap.</returns>
    /// <exception cref="CliException">The import stops; the rows of the batch are marked first.</exception>
    private async Task<int> SendBatchAsync(List<ImportRow> batch, int number, CancellationToken cancellationToken)
    {
        StringBuilder text = new();
        foreach (ImportRow row in batch)
        {
            text.Append(row.Line).Append('\n');
        }

        byte[] body = Utf8.GetBytes(text.ToString());
        string key = IdempotencyKeys.New();
        for (int attempt = 1; ; attempt++)
        {
            DateTimeOffset sentAt = _context.Now;

            // Kept until the answer is read: the body may still be on its way while the answer streams.
            using HttpRequestMessage request = CreateRequest(body, key);
            HttpResponseMessage response;
            try
            {
                response = await _api.SendRawAsync(request, cancellationToken);
            }
            catch (KyberwareApiException ex)
            {
                TimeSpan? wait = attempt < MaxAttempts ? RetryWait(ex) : null;
                if (wait is not TimeSpan delay)
                {
                    foreach (ImportRow row in batch)
                    {
                        row.MarkNotSent(NotSentDetail);
                    }

                    CliError error = ProblemTranslator.Translate(ex);
                    throw new CliException(error.Message, error.ExitCode, error.Hint, ex);
                }

                WriteProgress(ex.StatusCode == (int)HttpStatusCode.TooManyRequests
                    ? "The server is busy with other imports. Trying batch " + number.ToString(CultureInfo.InvariantCulture)
                        + " again in " + Seconds(delay) + " seconds."
                    : "An earlier attempt of batch " + number.ToString(CultureInfo.InvariantCulture)
                        + " is still running. Trying again in " + Seconds(delay) + " seconds.");
                try
                {
                    await _context.Delay(delay, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw Cancelled();
                }

                continue;
            }
            catch (CliException ex) when (ex.IsRedirect || ex.RequestNotSent)
            {
                // A redirect is answered before the endpoint runs, and a sign-in that failed or a server that is too old
                // did not take the request, so nothing of the batch was created.
                foreach (ImportRow row in batch)
                {
                    row.MarkNotSent(NotSentDetail);
                }

                throw;
            }
            catch (CliException)
            {
                // No answer at all: the server may have created rows before the connection failed.
                foreach (ImportRow row in batch)
                {
                    row.SentAt = sentAt;
                    row.MarkUnknown(NoAnswerDetail);
                }

                throw;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                foreach (ImportRow row in batch)
                {
                    row.SentAt = sentAt;
                    row.MarkUnknown(CancelledDetail);
                }

                throw Cancelled();
            }

            using (response)
            {
                DateTimeOffset since = response.Headers.Date ?? sentAt;
                foreach (ImportRow row in batch)
                {
                    row.SentAt = since;
                }

                return await ReadResultsAsync(response, batch, cancellationToken);
            }
        }
    }

    /// <summary>Reads the answer to a batch and records the result of each row.</summary>
    /// <param name="response">The 2xx answer.</param>
    /// <param name="batch">The rows of the batch.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>How many rows got a result; fewer than the batch when the server showed its row cap.</returns>
    /// <exception cref="CliException">The import stops; the rows without a result are marked first.</exception>
    private static async Task<int> ReadResultsAsync(HttpResponseMessage response, List<ImportRow> batch, CancellationToken cancellationToken)
    {
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null && KyberwareApiClient.IsJsonMediaType(mediaType))
        {
            return await ReadReplayAsync(response, batch, cancellationToken);
        }

        int position = 0;
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using StreamReader reader = new(stream, Utf8, detectEncodingFromByteOrderMarks: false);
            while (position < batch.Count)
            {
                string? line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    throw Stop(batch, position, "The server's answer ended before every row had a result.", EndedDetail);
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                BulkLinkResult? result = ParseResult(line);
                if (result is null)
                {
                    throw Stop(batch, position, "The server answered with a line that is not the result of a row.", UnreadableDetail);
                }

                if (IsRowCap(result))
                {
                    if (position > 0)
                    {
                        break;
                    }

                    foreach (ImportRow row in batch)
                    {
                        row.MarkNotSent(NotSentDetail);
                    }

                    throw new CliException("The server accepts no rows in a batch: " + result.Detail, ExitCodes.ServerError);
                }

                ImportRow current = batch[position];
                if (result.Ref is not null && !string.Equals(result.Ref, current.Ref, StringComparison.Ordinal))
                {
                    throw Stop(batch, position, "The server's answers did not line up with the rows sent.", MismatchDetail);
                }

                if (result.Ok)
                {
                    current.MarkCreated(result.Id, result.ShortUrl);
                }
                else
                {
                    current.MarkFailed(result.Error, result.Detail);
                }

                position++;
            }

            await DrainAsync(reader, cancellationToken);
            return position;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw Stop(batch, position, "The server's answer broke off before every row had a result.", BrokenDetail, ex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            MarkUnknown(batch, position, CancelledDetail);
            throw Cancelled();
        }
        catch (OperationCanceledException ex)
        {
            throw Stop(batch, position, "The server's answer timed out before every row had a result.", BrokenDetail, ex);
        }
    }

    /// <summary>
    /// Reads the rest of an answer after its last result, or after a row-cap line, up to its end, so the
    /// connection is closed only after the server has finished the batch: its cache invalidation, audit
    /// entry and idempotency record run after the last line, and a client that hangs up early cancels
    /// them. Nothing is expected there; a line that is not blank ends the reading, as does
    /// <see cref="DrainTimeout"/>.
    /// </summary>
    /// <param name="reader">The answer, positioned after the last line that was used.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the answer ended or was given up.</returns>
    /// <exception cref="CliException">
    /// Ctrl+C while waiting (exit code <see cref="ExitCodes.Cancelled"/>). Every row that got a result
    /// keeps it; any other failure here changes no row and is ignored.
    /// </exception>
    private static async Task DrainAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(DrainTimeout);
        try
        {
            while (await reader.ReadLineAsync(limit.Token) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw Cancelled();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
        {
            // Every row of the answer already has its result; a failure after the last one changes none.
        }
    }

    /// <summary>
    /// Handles a JSON answer: the summary of a finished batch replayed for the same key. Which of the
    /// rows it created cannot be told, so the import stops with every row of the batch unknown.
    /// </summary>
    /// <param name="response">The JSON answer.</param>
    /// <param name="batch">The rows of the batch.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>Never returns normally.</returns>
    /// <exception cref="CliException">Always: the import stops.</exception>
    private static async Task<int> ReadReplayAsync(HttpResponseMessage response, List<ImportRow> batch, CancellationToken cancellationToken)
    {
        string body;
        try
        {
            body = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw Stop(batch, 0, "The server's answer broke off before every row had a result.", BrokenDetail, ex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            MarkUnknown(batch, 0, CancelledDetail);
            throw Cancelled();
        }

        string? summary = ReadSummary(body);
        string detail = summary is null
            ? "The server answered with a JSON document instead of the results of the rows."
            : "The server returned the summary of an earlier import with the same key (" + summary + ").";
        throw Stop(batch, 0, detail, detail);
    }
}
