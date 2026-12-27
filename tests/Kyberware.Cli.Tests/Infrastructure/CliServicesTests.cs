using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class CliServicesTests
{
    private const string Key = "kyberware_AbCd1234_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefg";

    public static TheoryData<string> Encodings => ["none", "utf-8", "utf-16le", "utf-16be"];

    [Theory]
    [MemberData(nameof(Encodings))]
    public async Task Standard_input_reads_a_key_file_whatever_tool_saved_it(string encoding)
    {
        byte[] bytes = encoding switch
        {
            "none" => Encoding.ASCII.GetBytes(Key + "\r\n"),
            "utf-8" => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Key + "\r\n")],
            "utf-16le" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Key + "\r\n")],
            _ => [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(Key + "\r\n")],
        };

        using TextReader reader = CliServices.OpenStandardInput(new MemoryStream(bytes));
        string text = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);

        Assert.True(string.Equals(Key + "\r\n", text, StringComparison.Ordinal), "The key file did not read back as the key.");
    }

    /// <summary>
    /// With HTTP/3, .NET listens for changes of the network as soon as a server offers it, as Caddy does. The end of the
    /// program can then hang when a network interface comes or goes at this moment, for example because of Docker (#69).
    /// </summary>
    [Fact]
    public void The_program_does_not_use_http3()
    {
        using JsonDocument configuration = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "kyberware.runtimeconfig.json")));

        Assert.True(
            configuration.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties")
                .TryGetProperty("System.Net.SocketsHttpHandler.Http3Support", out JsonElement http3),
            "The setting is not in the project file.");
        Assert.Equal(JsonValueKind.False, http3.ValueKind);
    }

    [Fact]
    public void The_process_handler_drains_no_unfinished_answer()
    {
        using SocketsHttpHandler handler = CliServices.CreateHandler();

        Assert.Equal(TimeSpan.Zero, handler.ResponseDrainTimeout);
    }

    [Fact]
    public async Task An_event_stream_disposed_unread_closes_its_connection_at_once()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        string port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        using HttpClient http = CliServices.CreateHttpClient();
        Task<HttpResponseMessage> answer = http.GetAsync(
            new Uri("http://127.0.0.1:" + port + "/api/v1/analytics/stream"),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        // A stream that sent its snapshot and stays open, as the server's does.
        using TcpClient connection = await listener.AcceptTcpClientAsync(cancellationToken);
        NetworkStream stream = connection.GetStream();
        await ReadRequestAsync(stream, cancellationToken);
        byte[] snapshot = Encoding.ASCII.GetBytes("event: snapshot\ndata: {}\n\n");
        string head = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\n\r\n"
            + snapshot.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken);
        await stream.WriteAsync(snapshot, cancellationToken);
        await stream.WriteAsync("\r\n"u8.ToArray(), cancellationToken);

        // Disposed without a read, as a calibration does with its first answer.
        using (HttpResponseMessage response = await answer)
        {
            Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
            await body.DisposeAsync();
        }

        Stopwatch open = Stopwatch.StartNew();
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        byte[] buffer = new byte[256];
        try
        {
            while (await stream.ReadAsync(buffer, limit.Token) > 0)
            {
                // Whatever the client still sends; the end of the connection is what counts.
            }
        }
        catch (IOException)
        {
            // The client reset the connection: closed as well.
        }

        Assert.True(open.Elapsed < TimeSpan.FromSeconds(1), "The connection stayed open for " + open.Elapsed + " after the dispose.");
    }

    /// <summary>Reads a request up to its empty line.</summary>
    private static async Task ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] request = new byte[16 * 1024];
        int total = 0;
        while (request.AsSpan(0, total).IndexOf("\r\n\r\n"u8) < 0)
        {
            int read = await stream.ReadAsync(request.AsMemory(total), cancellationToken);
            Assert.True(read > 0, "The client closed the connection before its request ended.");
            total += read;
        }
    }
}
