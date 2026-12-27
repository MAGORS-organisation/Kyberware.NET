using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Configuration;
using Kyberware.Domain.Contracts;

using Microsoft.Win32.SafeHandles;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>
/// <see cref="StandardOutputPipe"/> over real pipes: a write after the reader went away fails, where .NET's console
/// stream would count it as done.
/// </summary>
public sealed class StandardOutputPipeTests
{
    /// <summary>The longest the CLI may run in the out-of-process test.</summary>
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void A_write_after_the_reader_of_a_pipe_went_away_throws()
    {
        using AnonymousPipeServerStream reader = new(PipeDirection.In);
        using SafePipeHandle writeEnd = reader.ClientSafePipeHandle;
        using Stream output = Assert.IsType<FileStream>(StandardOutputPipe.TryOpen(writeEnd.DangerousGetHandle()));

        output.Write("k"u8);
        Assert.Equal((int)'k', reader.ReadByte());
        reader.Dispose();

        Assert.Throws<IOException>(() => output.Write("w"u8));
        Assert.False(writeEnd.IsClosed);
    }

    [Fact]
    public void A_file_keeps_the_console_stream_and_its_handle_stays_open()
    {
        using ScratchDirectory scratch = new();
        string path = Path.Combine(scratch.FullPath, "out.txt");

        using (FileStream file = new(path, FileMode.CreateNew, FileAccess.Write))
        {
            Assert.Null(StandardOutputPipe.TryOpen(file.SafeFileHandle.DangerousGetHandle()));
            file.Write("still open"u8);
        }

        Assert.Equal("still open", File.ReadAllText(path));
    }

    [Fact]
    public void An_invalid_handle_keeps_the_console_stream()
    {
        Assert.Null(StandardOutputPipe.TryOpen(-1));
    }

    [Fact]
    public void On_windows_the_null_handle_keeps_the_console_stream()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "On Linux and macOS handle 0 is standard input, a valid descriptor.");
        Assert.Null(StandardOutputPipe.TryOpen(0));
    }

    [Fact]
    public async Task The_cli_ends_with_exit_code_1_when_the_reader_of_its_archive_goes_away()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using ScratchDirectory scratch = new();
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        using CancellationTokenSource stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task serving = ServeArchiveAsync(listener, 32L * 1024 * 1024, stopping.Token);
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using Process process = StartCli(scratch, port, "export", "-o", "-");
            process.StandardInput.Close();
            Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);

            // The first bytes of the archive arrive, then the reader goes away, as `| head -c 4` does.
            byte[] first = new byte[4];
            int read = await process.StandardOutput.BaseStream.ReadAsync(first, cancellationToken);
            Assert.True(read > 0, "The CLI wrote nothing to standard output.");
            process.StandardOutput.Dispose();

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ChildTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Kill(process);
                Assert.Fail("The CLI went on writing for " + ChildTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " seconds.");
            }

            Assert.Equal(ExitCodes.ServerError, process.ExitCode);
            Assert.Contains("Cannot write the archive to standard output", await stderr, StringComparison.Ordinal);
        }
        finally
        {
            await stopping.CancelAsync();
            listener.Stop();
            await serving;
        }
    }

    /// <summary>Starts the CLI apphost next to the test assembly against a server on 127.0.0.1.</summary>
    private static Process StartCli(ScratchDirectory scratch, int port, params string[] arguments)
    {
        string apphost = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "kyberware.exe" : "kyberware");
        Assert.True(File.Exists(apphost), "The CLI apphost " + apphost + " is not in the test output.");

        ProcessStartInfo start = new(apphost)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[CliEnvironment.ConfigDirectoryVariable] = scratch.ConfigDirectory;
        start.Environment[CliEnvironment.ServerVariable] = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
        start.Environment[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;
        _ = start.Environment.Remove(CliEnvironment.ProfileVariable);
        return Process.Start(start) ?? throw new InvalidOperationException(apphost + " did not start.");
    }

    /// <summary>
    /// Answers every request with a ZIP body of the given size until the client goes away; a connection that breaks
    /// just ends.
    /// </summary>
    private static async Task ServeArchiveAsync(TcpListener listener, long bytes, CancellationToken cancellationToken)
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }

            using (client)
            {
                try
                {
                    await AnswerArchiveAsync(client.GetStream(), bytes, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
                {
                    // The CLI went away, or the test ended.
                }
            }
        }
    }

    /// <summary>Reads a request up to its empty line and answers <c>200</c> with a ZIP body of the given size.</summary>
    private static async Task AnswerArchiveAsync(NetworkStream stream, long bytes, CancellationToken cancellationToken)
    {
        byte[] request = new byte[16 * 1024];
        int total = 0;
        while (request.AsSpan(0, total).IndexOf("\r\n\r\n"u8) < 0)
        {
            int read = await stream.ReadAsync(request.AsMemory(total), cancellationToken);
            total += read;
            if (read == 0 || total == request.Length)
            {
                return;
            }
        }

        string head = "HTTP/1.1 200 OK\r\n" + ManagementApiVersion.Header + ": " + ManagementApiVersion.Value
            + "\r\nContent-Type: application/zip\r\nContent-Length: " + bytes.ToString(CultureInfo.InvariantCulture)
            + "\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken);
        byte[] block = new byte[64 * 1024];
        "PK\u0003\u0004"u8.CopyTo(block);
        for (long sent = 0; sent < bytes; sent += block.Length)
        {
            await stream.WriteAsync(block.AsMemory(0, (int)Math.Min(block.Length, bytes - sent)), cancellationToken);
        }
    }

    /// <summary>Ends a process that is still running.</summary>
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // The process ended meanwhile, or cannot be ended; the test fails anyway.
        }
    }
}
