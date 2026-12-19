using System.Diagnostics.CodeAnalysis;

using Kyberware.Cli.Http;

namespace Kyberware.Cli.Watch;

/// <summary>
/// One open connection of the live statistics stream: its events in order (<see cref="NextAsync"/>), read by one
/// consumer at a time, until it is abandoned or disposed.
/// </summary>
/// <remarks>
/// <see cref="Abandon"/> may be called from another thread while a read waits: it cancels the connection's own token,
/// which is linked to the session's, so the waiting read ends with <see cref="OperationCanceledException"/>.
/// <see cref="DisposeAsync"/> abandons the connection, closes the answer (which frees the server's stream slot),
/// waits for the read in progress to end and then ends the reading.
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The connection is IAsyncDisposable: its body is read asynchronously and closed with DisposeAsync.")]
internal sealed class StreamConnection : IAsyncDisposable
{
    /// <summary>The answer, kept open for its body.</summary>
    private readonly ApiDownload _download;

    /// <summary>Cancels the reading of this connection; linked to the session's token.</summary>
    private readonly CancellationTokenSource _cancellation;

    /// <summary>The events of the body.</summary>
    private readonly IAsyncEnumerator<StreamEvent> _events;

    /// <summary>Guards <see cref="_move"/>, <see cref="_abandoned"/> and <see cref="_disposed"/>.</summary>
    private readonly Lock _gate = new();

    /// <summary>The read in progress or the last one, or <see langword="null"/> before the first.</summary>
    private Task<bool>? _move;

    /// <summary>Whether the connection was abandoned; no read starts after that.</summary>
    private bool _abandoned;

    /// <summary>Whether <see cref="DisposeAsync"/> ran.</summary>
    private bool _disposed;

    /// <summary>Creates the connection over a stream answer.</summary>
    /// <param name="download">The answer with a 2xx status and an event stream; the connection owns it.</param>
    /// <param name="number">The number of the connection in the session, from 1.</param>
    /// <param name="openedAt">When the answer arrived, by the session's clock.</param>
    /// <param name="sessionToken">The session's token; cancelling it ends the reading too.</param>
    public StreamConnection(ApiDownload download, int number, DateTimeOffset openedAt, CancellationToken sessionToken)
    {
        ArgumentNullException.ThrowIfNull(download);

        _download = download;
        Number = number;
        OpenedAt = openedAt;
        ServerDate = download.ServerDate;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        _events = AnalyticsEventReader.ReadAsync(download.Body, _cancellation.Token).GetAsyncEnumerator(_cancellation.Token);
    }

    /// <summary>The number of the connection in the session, from 1.</summary>
    public int Number { get; }

    /// <summary>When the answer arrived, by the session's clock.</summary>
    public DateTimeOffset OpenedAt { get; }

    /// <summary>The answer's <c>Date</c> header, or <see langword="null"/>.</summary>
    public DateTimeOffset? ServerDate { get; }

    /// <summary>Whether the connection was abandoned (<see cref="Abandon"/>) or disposed.</summary>
    public bool IsAbandoned
    {
        get
        {
            lock (_gate)
            {
                return _abandoned;
            }
        }
    }

    /// <summary>Reads the next event.</summary>
    /// <returns>The event, or <see langword="null"/> when the body ended cleanly.</returns>
    /// <exception cref="IOException">The body broke off.</exception>
    /// <exception cref="HttpRequestException">The body broke off.</exception>
    /// <exception cref="CliException">The event cannot be read (E6).</exception>
    /// <exception cref="OperationCanceledException">The connection was abandoned or the session ended.</exception>
    public async ValueTask<StreamEvent?> NextAsync()
    {
        Task<bool> move;
        lock (_gate)
        {
            if (_abandoned)
            {
                throw new OperationCanceledException("The connection was abandoned.");
            }

            move = _events.MoveNextAsync().AsTask();
            _move = move;
        }

        return await move ? _events.Current : null;
    }

    /// <summary>Abandons the connection: a waiting read ends, and no read starts any more. A second call does nothing.</summary>
    public void Abandon()
    {
        lock (_gate)
        {
            if (_abandoned)
            {
                return;
            }

            _abandoned = true;
        }

        // Outside the lock: a waiting read may finish on this thread while the token is cancelled.
        _cancellation.Cancel();
    }

    /// <summary>Abandons the connection, closes the answer and ends the reading. A second call does nothing.</summary>
    /// <returns>A task that completes when the connection is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Abandon();
        await _download.DisposeAsync();

        Task<bool>? move;
        lock (_gate)
        {
            move = _move;
        }

        if (move is not null)
        {
            // The read ends once the token is cancelled and the body closed; its outcome no longer matters.
            await ((Task)move).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        await _events.DisposeAsync();
        _cancellation.Dispose();
    }
}
