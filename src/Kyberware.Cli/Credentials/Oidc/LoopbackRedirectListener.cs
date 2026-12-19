using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

using Kyberware.Cli.Output;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Receives the browser's answer of a sign-in on <c>http://127.0.0.1:&lt;port&gt;/callback</c> (RFC 8252 §7.3): a
/// minimal HTTP/1.x listener on real sockets, IPv4 loopback only.
/// </summary>
/// <remarks>
/// <para>
/// Connections are handled each on a task of its own, at most 16 at once (more are closed at once), with a 10-second
/// deadline to send at most 8,192 bytes up to the empty line. Headers are not interpreted and a body is never read.
/// A <c>GET /callback</c> whose <c>state</c> is the expected one completes <see cref="WaitAsync"/> before its page is
/// written; another state gets a 400 page and the listener keeps waiting.
/// </para>
/// <para>
/// Every page is fixed text: nothing of the request or the identity provider is ever echoed into it.
/// </para>
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The listener is IAsyncDisposable: DisposeAsync stops it and waits for the handlers that are still writing.")]
internal sealed class LoopbackRedirectListener : IAsyncDisposable
{
    /// <summary>The page of a sign-in that the terminal goes on with.</summary>
    internal const string SuccessText = "Signed in. You can close this tab and return to the terminal.";

    /// <summary>The page of an answer with an error, or without a code.</summary>
    internal const string ErrorText = "The sign-in did not complete. The terminal says why. You can close this tab.";

    /// <summary>The page of an answer whose state belongs to another sign-in.</summary>
    internal const string WrongStateText = "This answer does not belong to the sign-in waiting in the terminal. You can close this tab.";

    /// <summary>The page of a path other than the callback.</summary>
    internal const string NotFoundText = "Not found.";

    /// <summary>The page of a method other than <c>GET</c>.</summary>
    internal const string MethodNotAllowedText = "Method not allowed.";

    /// <summary>How long <see cref="DisposeAsync"/> waits for handlers that are still writing.</summary>
    private static readonly TimeSpan HandlerDrain = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the accept loop waits after a failed accept that is not a single broken connection, for example when
    /// no file descriptor is left, so a failure that lasts does not spin.
    /// </summary>
    private static readonly TimeSpan AcceptRetryPause = TimeSpan.FromMilliseconds(100);

    /// <summary>The socket listener.</summary>
    private readonly TcpListener _listener;

    /// <summary>Accepts the next connection of <see cref="_listener"/>.</summary>
    private readonly Func<TcpListener, CancellationToken, ValueTask<TcpClient>> _accept;

    /// <summary>Stops the accept loop and the handlers.</summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>Guards <see cref="_handlers"/>, <see cref="_expectedState"/> and <see cref="_answer"/>.</summary>
    private readonly Lock _gate = new();

    /// <summary>The handlers that are running.</summary>
    private readonly HashSet<Task> _handlers = [];

    /// <summary>The accept loop.</summary>
    private readonly Task _accepting;

    /// <summary>The state <see cref="WaitAsync"/> waits for, or <see langword="null"/> before it is called.</summary>
    private string? _expectedState;

    /// <summary>Completed with the answer whose state is the expected one.</summary>
    private TaskCompletionSource<AuthorizationAnswer>? _answer;

    /// <summary>Cancels <see cref="_answer"/> when the token of <see cref="WaitAsync"/> is cancelled.</summary>
    private CancellationTokenRegistration _cancellation;

    /// <summary>The number of connections being handled.</summary>
    private int _active;

    /// <summary>Whether <see cref="DisposeAsync"/> ran.</summary>
    private int _disposed;

    /// <summary>Creates the listener over a started socket listener and starts accepting.</summary>
    /// <param name="listener">The started listener.</param>
    /// <param name="accept">Accepts the next connection of the listener.</param>
    private LoopbackRedirectListener(TcpListener listener, Func<TcpListener, CancellationToken, ValueTask<TcpClient>> accept)
    {
        _listener = listener;
        _accept = accept;
        LocalEndpoint = (IPEndPoint)listener.LocalEndpoint;
        Port = LocalEndpoint.Port;
        RedirectUri = new Uri(
            "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + OidcConstants.CallbackPath,
            UriKind.Absolute);

        // On the thread pool, without the caller's synchronization context: Start returns at once, and the handlers
        // never wait for a thread the caller may be blocking, for example a browser launch that waits for its opener.
        _accepting = Task.Run(AcceptAsync);
    }

    /// <summary>The port the listener uses.</summary>
    public int Port { get; }

    /// <summary>The redirect address of the sign-in: <c>http://127.0.0.1:&lt;port&gt;/callback</c>.</summary>
    public Uri RedirectUri { get; }

    /// <summary>The address the listener is bound to: 127.0.0.1 and <see cref="Port"/>.</summary>
    public IPEndPoint LocalEndpoint { get; }

    /// <summary>Starts listening on 127.0.0.1, with exclusive use of the port on Windows.</summary>
    /// <param name="port">The port, or 0 for a free one.</param>
    /// <param name="platform">The operating system the CLI runs on, which words a refused port.</param>
    /// <returns>The listener, which the caller disposes.</returns>
    /// <exception cref="CliException">The port cannot be used (exit code <see cref="ExitCodes.ServerError"/>).</exception>
    public static LoopbackRedirectListener Start(int port, OSPlatform platform) =>
        Start(port, platform, static (listener, cancellationToken) => listener.AcceptTcpClientAsync(cancellationToken));

    /// <summary>Starts listening on 127.0.0.1 with another way to accept a connection, for tests.</summary>
    /// <param name="port">The port, or 0 for a free one.</param>
    /// <param name="platform">The operating system the CLI runs on, which words a refused port.</param>
    /// <param name="accept">Accepts the next connection of the socket listener.</param>
    /// <returns>The listener, which the caller disposes.</returns>
    /// <exception cref="CliException">The port cannot be used (exit code <see cref="ExitCodes.ServerError"/>).</exception>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The socket listener belongs to the returned listener, which disposes it; it is disposed here when it cannot start.")]
    internal static LoopbackRedirectListener Start(
        int port,
        OSPlatform platform,
        Func<TcpListener, CancellationToken, ValueTask<TcpClient>> accept)
    {
        ArgumentNullException.ThrowIfNull(accept);
        ArgumentOutOfRangeException.ThrowIfNegative(port);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, IPEndPoint.MaxPort);

        TcpListener listener = new(IPAddress.Loopback, port);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                listener.ExclusiveAddressUse = true;
            }

            listener.Start();
        }
        catch (SocketException exception)
        {
            listener.Dispose();
            throw BindFailure(exception, port, platform);
        }

        return new LoopbackRedirectListener(listener, accept);
    }

    /// <summary>The failure for a port the listener cannot use, worded for the operating system.</summary>
    /// <param name="exception">The failure of the socket.</param>
    /// <param name="port">The port that was asked for, or 0 for a free one.</param>
    /// <param name="platform">The operating system the CLI runs on.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.ServerError"/>), with the socket failure as its cause.</returns>
    internal static CliException BindFailure(SocketException exception, int port, OSPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(exception);

        string shown = port.ToString(CultureInfo.InvariantCulture);
        if (exception.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            return new CliException(
                "Port " + shown + " on 127.0.0.1 is in use, so the browser's answer cannot be received there.",
                ExitCodes.ServerError,
                "Free the port, or use another one with `kyberware login --port <port>` if the identity provider allows it.",
                exception);
        }

        if (exception.SocketErrorCode == SocketError.AccessDenied && platform == OSPlatform.Windows && port != 0)
        {
            return new CliException(
                "Windows does not let the CLI use port " + shown + " on 127.0.0.1 (it may be reserved, for example for Hyper-V, WSL"
                    + " or Docker, or held by another program), so the browser's answer cannot be received there.",
                ExitCodes.ServerError,
                "Use another port with `kyberware login --port <port>` if the identity provider allows it;"
                    + " `netsh interface ipv4 show excludedportrange protocol=tcp` lists the reserved ports.",
                exception);
        }

        string reason = TerminalText.Sanitize(exception.Message).TrimEnd().TrimEnd('.');
        return new CliException(
            "The CLI cannot listen on 127.0.0.1 for the browser's answer: " + reason + ".",
            ExitCodes.ServerError,
            "Sign in with a code on another device: `kyberware login --device`, or use an API key.",
            exception);
    }

    /// <summary>Waits for the answer whose <c>state</c> is the one this sign-in sent.</summary>
    /// <param name="state">The state.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>
    /// The answer; its state is <paramref name="state"/>. The task is complete as soon as the answer arrived, before
    /// its page is written, so a caller that checks it after the browser's request ended finds it complete.
    /// </returns>
    /// <exception cref="InvalidOperationException">The listener already waits for an answer.</exception>
    public Task<AuthorizationAnswer> WaitAsync(string state, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(state);

        TaskCompletionSource<AuthorizationAnswer> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_answer is not null)
            {
                throw new InvalidOperationException("The listener already waits for an answer.");
            }

            _expectedState = state;
            _answer = answer;
        }

        // The answer's own task, not a WaitAsync wrapper, which would complete later on another thread.
        _cancellation = cancellationToken.Register(() => answer.TrySetCanceled(cancellationToken));
        return answer.Task;
    }

    /// <summary>
    /// Stops accepting, ends a wait that is still open, and waits at most 2 seconds for the handlers that are still
    /// writing; the port is free afterwards.
    /// </summary>
    /// <returns>A task that completes when the listener is stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stopping.CancelAsync();
        _listener.Stop();
        _listener.Dispose();
        await _cancellation.DisposeAsync();

        Task[] running;
        lock (_gate)
        {
            _ = _answer?.TrySetCanceled();
            running = [.. _handlers, _accepting];
        }

        try
        {
            await Task.WhenAll(running).WaitAsync(HandlerDrain);
        }
        catch (TimeoutException)
        {
            // A handler that is still writing is cut off: its connection closes with the process.
        }

        _stopping.Dispose();
    }

    /// <summary>The bytes of a response page: the status line, the fixed headers and the page.</summary>
    /// <param name="status">The status code.</param>
    /// <param name="reason">The reason phrase.</param>
    /// <param name="text">The one paragraph of the page, fixed text.</param>
    /// <returns>The response.</returns>
    internal static byte[] Page(int status, string reason, string text)
    {
        string html = "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Kyberware CLI</title></head>"
            + "<body><p>" + text + "</p></body></html>";
        byte[] body = Encoding.UTF8.GetBytes(html);

        StringBuilder head = new();
        head.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(reason).Append("\r\n");
        head.Append("Content-Type: text/html; charset=utf-8\r\n");
        head.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        head.Append("Cache-Control: no-store\r\n");
        head.Append("Connection: close\r\n");
        head.Append("Content-Security-Policy: default-src 'none'\r\n");
        head.Append("Referrer-Policy: no-referrer\r\n");
        head.Append("X-Content-Type-Options: nosniff\r\n");
        if (status == 405)
        {
            head.Append("Allow: GET\r\n");
        }

        head.Append("\r\n");
        return [.. Encoding.ASCII.GetBytes(head.ToString()), .. body];
    }

    /// <summary>Accepts connections until the listener stops, each handled on a task of its own.</summary>
    /// <returns>A task that completes when the listener stops.</returns>
    /// <remarks>
    /// Only the listener's own end stops the loop. An accept also fails for one connection alone: a connection reset
    /// while it waited in the queue (<c>WSAECONNRESET</c> on Windows, <c>ECONNABORTED</c> on macOS and BSD), for example
    /// by a port scanner, or no file descriptor left. The loop then goes on, so the browser's answer that follows is
    /// still read.
    /// </remarks>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Each connection belongs to its handler, which disposes it; one over the limit is disposed here.")]
    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _accept(_listener, _stopping.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            catch (SocketException) when (_stopping.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode is not (SocketError.ConnectionReset or SocketError.ConnectionAborted)
                    && !await PauseAsync())
                {
                    return;
                }

                continue;
            }

            if (Interlocked.Increment(ref _active) > OidcConstants.MaxConcurrentConnections)
            {
                _ = Interlocked.Decrement(ref _active);
                client.Dispose();
                continue;
            }

            Task handler = HandleAsync(client);
            lock (_gate)
            {
                if (!handler.IsCompleted)
                {
                    _ = _handlers.Add(handler);
                }
            }

            _ = handler.ContinueWith(Forget, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>Waits <see cref="AcceptRetryPause"/> before the next accept.</summary>
    /// <returns><see langword="false"/> when the listener stopped meanwhile.</returns>
    private async Task<bool> PauseAsync()
    {
        try
        {
            await Task.Delay(AcceptRetryPause, _stopping.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Removes a finished handler from the running ones.</summary>
    /// <param name="handler">The handler.</param>
    private void Forget(Task handler)
    {
        lock (_gate)
        {
            _ = _handlers.Remove(handler);
        }
    }

    /// <summary>Reads one request and answers it; any failure of the connection just closes it.</summary>
    /// <param name="client">The connection, which the handler disposes.</param>
    /// <returns>A task that completes when the connection is closed.</returns>
    private async Task HandleAsync(TcpClient client)
    {
        await Task.Yield();
        try
        {
            using (client)
            using (CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token))
            {
                deadline.CancelAfter(OidcConstants.ConnectionReadTimeout);
                await using NetworkStream stream = client.GetStream();
                string? requestLine = await ReadRequestLineAsync(stream, deadline.Token);
                if (requestLine is null)
                {
                    return;
                }

                byte[]? response = Respond(requestLine);
                if (response is not null)
                {
                    await stream.WriteAsync(response, _stopping.Token);
                    await stream.FlushAsync(_stopping.Token);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The connection broke, timed out or the listener stopped: there is nobody to answer.
        }
        finally
        {
            _ = Interlocked.Decrement(ref _active);
        }
    }

    /// <summary>
    /// Reads a request up to its empty line, at most <see cref="OidcConstants.MaxCallbackRequestBytes"/> bytes, and
    /// returns its first line.
    /// </summary>
    /// <param name="stream">The connection.</param>
    /// <param name="cancellationToken">The deadline.</param>
    /// <returns>The request line, or <see langword="null"/> when the request ended early or is too long.</returns>
    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[OidcConstants.MaxCallbackRequestBytes];
        int total = 0;
        while (true)
        {
            if (total == buffer.Length)
            {
                return null;
            }

            int read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken);
            if (read == 0)
            {
                return null;
            }

            int searchFrom = Math.Max(0, total - 3);
            total += read;
            int end = HeaderEnd(buffer.AsSpan(searchFrom, total - searchFrom));
            if (end >= 0)
            {
                int lineEnd = buffer.AsSpan(0, total).IndexOf((byte)'\n');
                string line = Encoding.Latin1.GetString(buffer, 0, lineEnd);
                return line.TrimEnd('\r');
            }
        }
    }

    /// <summary>The position of the empty line that ends the headers: <c>\r\n\r\n</c> or <c>\n\n</c>.</summary>
    /// <param name="bytes">The bytes to search.</param>
    /// <returns>The index, or -1.</returns>
    private static int HeaderEnd(ReadOnlySpan<byte> bytes)
    {
        int crlf = bytes.IndexOf("\r\n\r\n"u8);
        return crlf >= 0 ? crlf : bytes.IndexOf("\n\n"u8);
    }

    /// <summary>The response to a request line, or <see langword="null"/> for a malformed request, which is just closed.</summary>
    /// <param name="requestLine">The request line.</param>
    /// <returns>The response bytes, or <see langword="null"/>.</returns>
    private byte[]? Respond(string requestLine)
    {
        string[] parts = requestLine.Split(' ');
        if (parts.Length != 3
            || parts[0].Length == 0
            || parts[2] is not ("HTTP/1.0" or "HTTP/1.1"))
        {
            return null;
        }

        if (!string.Equals(parts[0], "GET", StringComparison.Ordinal))
        {
            return Page(405, "Method Not Allowed", MethodNotAllowedText);
        }

        string target = parts[1];
        if (!target.StartsWith('/'))
        {
            return null;
        }

        int query = target.IndexOf('?', StringComparison.Ordinal);
        string path = query < 0 ? target : target[..query];
        if (!string.Equals(path, OidcConstants.CallbackPath, StringComparison.Ordinal))
        {
            return Page(404, "Not Found", NotFoundText);
        }

        AuthorizationAnswer? answer = Uri.TryCreate(
            "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + target,
            UriKind.Absolute,
            out Uri? address)
            ? AuthorizationAnswer.Parse(address, RedirectUri)
            : null;

        TaskCompletionSource<AuthorizationAnswer>? waiting;
        lock (_gate)
        {
            waiting = answer is not null && string.Equals(answer.State, _expectedState, StringComparison.Ordinal) ? _answer : null;
        }

        if (waiting is null || answer is null)
        {
            return Page(400, "Bad Request", WrongStateText);
        }

        // The terminal goes on before the page is written, so a browser that never reads it holds nothing up.
        _ = waiting.TrySetResult(answer);
        return answer.Error is null && answer.Code is not null
            ? Page(200, "OK", SuccessText)
            : Page(200, "OK", ErrorText);
    }
}
