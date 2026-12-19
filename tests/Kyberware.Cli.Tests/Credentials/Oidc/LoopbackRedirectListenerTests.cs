using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

using Kyberware.Cli.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class LoopbackRedirectListenerTests
{
    private static readonly OSPlatform Platform = OSPlatform.Create("TEST");

    [Fact]
    public async Task Port_0_binds_a_free_port_of_127_0_0_1_only()
    {
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);

        Assert.Equal(IPAddress.Loopback, listener.LocalEndpoint.Address);
        Assert.NotEqual(0, listener.Port);
        Assert.Equal(listener.Port, listener.LocalEndpoint.Port);
        Assert.Equal("http://127.0.0.1:" + Text(listener.Port) + "/callback", listener.RedirectUri.AbsoluteUri);
    }

    [Fact]
    public async Task A_port_in_use_ends_with_exit_code_1()
    {
        // Windows may refuse an exclusively used port as in use or as access denied; both texts name the port.
        OSPlatform platform = OperatingSystem.IsWindows() ? OSPlatform.Windows : Platform;
        await using LoopbackRedirectListener first = LoopbackRedirectListener.Start(0, platform);

        CliException error = Assert.Throws<CliException>(() => LoopbackRedirectListener.Start(first.Port, platform));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Contains(Text(first.Port), error.Message, StringComparison.Ordinal);
        Assert.Contains("--port <port>", error.Hint, StringComparison.Ordinal);
        Assert.IsType<SocketException>(error.InnerException);
    }

    [Fact]
    public async Task The_answer_with_the_expected_state_completes_the_wait_and_gets_the_success_page_with_every_header()
    {
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);
        Task<AuthorizationAnswer> wait = listener.WaitAsync("sTaTe", TestContext.Current.CancellationToken);

        string response = await RawAsync(listener.Port, "GET /callback?code=cOdE&state=sTaTe HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");

        Assert.True(wait.IsCompleted);
        AuthorizationAnswer answer = await wait;
        Assert.Equal("cOdE", answer.Code);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", response, StringComparison.Ordinal);
        foreach (string header in new[]
        {
            "Content-Type: text/html; charset=utf-8",
            "Cache-Control: no-store",
            "Connection: close",
            "Content-Security-Policy: default-src 'none'",
            "Referrer-Policy: no-referrer",
            "X-Content-Type-Options: nosniff",
        })
        {
            Assert.Contains("\r\n" + header + "\r\n", response, StringComparison.Ordinal);
        }

        string body = response[(response.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        Assert.Contains("\r\nContent-Length: " + Text(Encoding.UTF8.GetByteCount(body)) + "\r\n", response, StringComparison.Ordinal);
        Assert.Contains("<title>Kyberware CLI</title>", body, StringComparison.Ordinal);
        Assert.Contains("<p>" + LoopbackRedirectListener.SuccessText + "</p>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("cOdE", body, StringComparison.Ordinal);
        Assert.DoesNotContain("sTaTe", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_error_answer_gets_the_fixed_error_page_without_the_description()
    {
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);
        Task<AuthorizationAnswer> wait = listener.WaitAsync("s", TestContext.Current.CancellationToken);

        string response = await RawAsync(
            listener.Port,
            "GET /callback?error=server_error&error_description=%3Cscript%3Ealert(1)%3C%2Fscript%3E&state=s HTTP/1.1\r\n\r\n");

        Assert.Equal("server_error", (await wait).Error);
        Assert.Contains("<p>" + LoopbackRedirectListener.ErrorText + "</p>", response, StringComparison.Ordinal);
        Assert.DoesNotContain("script", response, StringComparison.Ordinal);
        Assert.DoesNotContain("server_error", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_state_gets_400_and_the_listener_keeps_waiting()
    {
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);
        Task<AuthorizationAnswer> wait = listener.WaitAsync("mine", TestContext.Current.CancellationToken);

        string wrong = await RawAsync(listener.Port, "GET /callback?code=c&state=theirs HTTP/1.1\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 400 Bad Request\r\n", wrong, StringComparison.Ordinal);
        Assert.Contains(LoopbackRedirectListener.WrongStateText, wrong, StringComparison.Ordinal);
        Assert.DoesNotContain("theirs", wrong, StringComparison.Ordinal);
        Assert.False(wait.IsCompleted);

        _ = await RawAsync(listener.Port, "GET /callback?code=c&state=mine HTTP/1.0\r\n\r\n");
        Assert.Equal("mine", (await wait).State);
    }

    [Theory]
    [InlineData("GET /favicon.ico HTTP/1.1\r\n\r\n", "HTTP/1.1 404 Not Found\r\n", LoopbackRedirectListener.NotFoundText)]
    [InlineData("POST /callback?code=c&state=s HTTP/1.1\r\nContent-Length: 0\r\n\r\n", "HTTP/1.1 405 Method Not Allowed\r\n", LoopbackRedirectListener.MethodNotAllowedText)]
    public async Task Other_paths_and_methods_get_fixed_pages(string request, string statusLine, string text)
    {
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);
        Task<AuthorizationAnswer> wait = listener.WaitAsync("s", TestContext.Current.CancellationToken);

        string response = await RawAsync(listener.Port, request);

        Assert.StartsWith(statusLine, response, StringComparison.Ordinal);
        Assert.Contains("<p>" + text + "</p>", response, StringComparison.Ordinal);
        Assert.False(wait.IsCompleted);
    }

    [Fact]
    public async Task A_request_of_more_than_8192_bytes_without_its_end_is_closed_unanswered()
    {
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);

        string response = await RawAsync(listener.Port, "GET /callback?state=" + new string('a', OidcConstants.MaxCallbackRequestBytes));

        Assert.Equal(string.Empty, response);
    }

    [Fact]
    public async Task A_silent_connection_does_not_block_another_one()
    {
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);
        Task<AuthorizationAnswer> wait = listener.WaitAsync("s", TestContext.Current.CancellationToken);
        using TcpClient silent = new();
        await silent.ConnectAsync(IPAddress.Loopback, listener.Port, TestContext.Current.CancellationToken);

        string response = await RawAsync(listener.Port, "GET /callback?code=c&state=s HTTP/1.1\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 200 OK", response, StringComparison.Ordinal);
        Assert.Equal("c", (await wait).Code);
    }

    [Theory]
    [InlineData(SocketError.ConnectionReset)]
    [InlineData(SocketError.ConnectionAborted)]
    [InlineData(SocketError.TooManyOpenSockets)]
    public async Task An_accept_that_fails_for_one_connection_leaves_the_listener_accepting(SocketError error)
    {
        int accepts = 0;
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(
            0,
            Platform,
            (socket, cancellationToken) => Interlocked.Increment(ref accepts) == 1
                ? ValueTask.FromException<TcpClient>(new SocketException((int)error))
                : socket.AcceptTcpClientAsync(cancellationToken));
        Task<AuthorizationAnswer> wait = listener.WaitAsync("s", TestContext.Current.CancellationToken);

        Task<string> response = RawAsync(listener.Port, "GET /callback?code=c&state=s HTTP/1.1\r\n\r\n");
        AuthorizationAnswer answer = await wait.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal("c", answer.Code);
        Assert.StartsWith("HTTP/1.1 200 OK", await response, StringComparison.Ordinal);
        Assert.True(Volatile.Read(ref accepts) >= 2);
    }

    [Fact]
    public async Task Dispose_frees_the_port_and_cancels_the_wait()
    {
        LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);
        int port = listener.Port;
        Task<AuthorizationAnswer> wait = listener.WaitAsync("s", TestContext.Current.CancellationToken);

        await listener.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        using TcpListener again = new(IPAddress.Loopback, port);
        again.Start();
        again.Stop();
    }

    [Fact]
    public async Task A_cancelled_wait_ends_with_a_cancellation()
    {
        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(0, Platform);
        using CancellationTokenSource cancellation = new();
        Task<AuthorizationAnswer> wait = listener.WaitAsync("s", cancellation.Token);

        await cancellation.CancelAsync();

        Assert.True(wait.IsCanceled);
    }

    [Fact]
    public void An_address_in_use_names_the_port_and_another_one()
    {
        CliException error = LoopbackRedirectListener.BindFailure(new SocketException((int)SocketError.AddressAlreadyInUse), 8400, OSPlatform.Linux);

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("Port 8400 on 127.0.0.1 is in use, so the browser's answer cannot be received there.", error.Message);
        Assert.Equal(
            "Free the port, or use another one with `kyberware login --port <port>` if the identity provider allows it.",
            error.Hint);
    }

    [Fact]
    public void A_refused_port_on_Windows_names_the_reserved_ranges_and_netsh()
    {
        CliException error = LoopbackRedirectListener.BindFailure(new SocketException((int)SocketError.AccessDenied), 8400, OSPlatform.Windows);

        Assert.Equal(
            "Windows does not let the CLI use port 8400 on 127.0.0.1 (it may be reserved, for example for Hyper-V, WSL or Docker, or held"
                + " by another program), so the browser's answer cannot be received there.",
            error.Message);
        Assert.Equal(
            "Use another port with `kyberware login --port <port>` if the identity provider allows it;"
                + " `netsh interface ipv4 show excludedportrange protocol=tcp` lists the reserved ports.",
            error.Hint);
    }

    [Theory]
    [InlineData(SocketError.AccessDenied, 0, "Windows")]
    [InlineData(SocketError.AccessDenied, 8400, "Linux")]
    [InlineData(SocketError.AccessDenied, 8400, "OSX")]
    [InlineData(SocketError.NetworkDown, 8400, "Windows")]
    public void Other_failures_get_the_generic_text_with_the_reason(SocketError code, int port, string platform)
    {
        SocketException cause = new((int)code);

        CliException error = LoopbackRedirectListener.BindFailure(cause, port, OSPlatform.Create(platform.ToUpperInvariant()));

        Assert.StartsWith("The CLI cannot listen on 127.0.0.1 for the browser's answer: ", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(".", error.Message, StringComparison.Ordinal);
        Assert.Equal("Sign in with a code on another device: `kyberware login --device`, or use an API key.", error.Hint);
        Assert.Same(cause, error.InnerException);
    }

    /// <summary>Sends raw bytes to the listener and reads its whole answer; a connection it closes or resets reads as empty.</summary>
    private static async Task<string> RawAsync(int port, string request)
    {
        using TcpClient client = new();
        await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
        NetworkStream stream = client.GetStream();
        using MemoryStream received = new();
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), TestContext.Current.CancellationToken);
            await stream.CopyToAsync(received, TestContext.Current.CancellationToken);
        }
        catch (IOException)
        {
            // The listener closed the connection while the request was still being sent.
        }

        return Encoding.UTF8.GetString(received.ToArray());
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
