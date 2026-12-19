using System.Text;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Configuration;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class LocalFilesTests : IDisposable
{
    private const long Limit = 1024 * 1024;

    private readonly ScratchDirectory _scratch = new();

    public static TheoryData<string> Encodings => ["utf-8-bom", "utf-16le", "utf-16be", "utf-32le", "none"];

    [Theory]
    [MemberData(nameof(Encodings))]
    public async Task Text_is_decoded_by_its_byte_order_mark_and_the_mark_is_dropped(string encoding)
    {
        const string Text = "rules:\n  - id: ľudia-čšž\n";
        byte[] bytes = encoding switch
        {
            "utf-8-bom" => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Text)],
            "utf-16le" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Text)],
            "utf-16be" => [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(Text)],
            "utf-32le" => [.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes(Text)],
            _ => Encoding.UTF8.GetBytes(Text),
        };
        string path = Write("rules.yaml", bytes);

        string read = await LocalFiles.ReadTextAsync(path, NoStdin, Limit, TestContext.Current.CancellationToken);

        Assert.Equal(Text, read);
    }

    [Fact]
    public async Task A_dash_reads_standard_input_as_raw_bytes()
    {
        byte[] bytes = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("autumn,ľ\n")];

        string read = await LocalFiles.ReadTextAsync("-", () => new MemoryStream(bytes), Limit, TestContext.Current.CancellationToken);

        Assert.Equal("autumn,ľ\n", read);
    }

    [Fact]
    public async Task Bytes_that_are_not_utf8_are_refused_with_invalid_data()
    {
        string path = Write("rules.yaml", [0x69, 0x64, 0x3A, 0x20, 0xE9, 0x0A]);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.ReadTextAsync(path, NoStdin, Limit, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("The file " + path + " is not valid UTF-8. Save it as UTF-8.", error.Message);
    }

    [Fact]
    public async Task Standard_input_that_is_not_utf8_is_named_as_such()
    {
        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.ReadTextAsync("-", () => new MemoryStream([0xFF, 0x41]), Limit, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("Standard input is not valid UTF-8. Save it as UTF-8.", error.Message);
    }

    [Fact]
    public async Task A_missing_file_is_a_usage_error()
    {
        string path = Path.Combine(_scratch.FullPath, "missing.yaml");

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.ReadTextAsync(path, NoStdin, Limit, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The file " + path + " does not exist.", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public async Task An_empty_or_blank_file_name_is_a_usage_error_for_reading_and_writing(string path)
    {
        CliException text = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.ReadTextAsync(path, NoStdin, Limit, TestContext.Current.CancellationToken));
        CliException read = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.ReadBytesAsync(path, Limit, TestContext.Current.CancellationToken));
        CliException write = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteBytesAsync(path, new byte[] { 1 }, overwrite: true, TestContext.Current.CancellationToken));

        foreach (CliException error in new[] { text, read, write })
        {
            Assert.Equal(ExitCodes.Usage, error.ExitCode);
            Assert.Equal(LocalFiles.EmptyNameMessage, error.Message);
        }
    }

    [Fact]
    public async Task A_directory_cannot_be_read()
    {
        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.ReadBytesAsync(_scratch.FullPath, Limit, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Cannot read " + _scratch.FullPath + ": it is a directory.", error.Message);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_refused()
    {
        string path = Write("big.ndjson", new byte[(2 * 1024 * 1024) + 1]);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.ReadTextAsync(path, NoStdin, 2 * 1024 * 1024, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal(path + " is larger than 2 MiB.", error.Message);
    }

    [Fact]
    public async Task Standard_input_over_the_limit_is_refused()
    {
        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.ReadTextAsync("-", () => new MemoryStream(new byte[(1024 * 1024) + 1]), 1024 * 1024, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("Standard input is larger than 1 MiB.", error.Message);
    }

    [Fact]
    public async Task A_write_goes_through_a_temporary_file_and_leaves_none_behind()
    {
        string path = Path.Combine(_scratch.FullPath, "autumn.png");

        await LocalFiles.WriteBytesAsync(path, new byte[] { 1, 2, 3 }, overwrite: false, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(new[] { "autumn.png" }, Directory.GetFiles(_scratch.FullPath).Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_existing_file_is_kept_without_overwrite_and_replaced_with_it()
    {
        string path = Write("autumn.png", [9]);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteBytesAsync(path, new byte[] { 1 }, overwrite: false, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(path + " already exists. Add --force to replace it.", error.Message);
        Assert.Equal(new byte[] { 9 }, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));

        await LocalFiles.WriteBytesAsync(path, new byte[] { 1 }, overwrite: true, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Single(Directory.GetFiles(_scratch.FullPath));
    }

    [Fact]
    public async Task A_directory_cannot_be_written()
    {
        string path = Path.Combine(_scratch.FullPath, "out.png");
        Directory.CreateDirectory(path);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteBytesAsync(path, new byte[] { 1 }, overwrite: true, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Cannot write " + path + ": it is a directory.", error.Message);
    }

    [Fact]
    public async Task A_file_in_a_missing_directory_cannot_be_written()
    {
        string path = Path.Combine(_scratch.FullPath, "missing", "out.png");

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteBytesAsync(path, new byte[] { 1 }, overwrite: false, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.StartsWith("Cannot write " + path + ": ", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(".", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("..", error.Message[^2..], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_only_target_cannot_be_replaced()
    {
        string path = Write("autumn.png", [9]);
        string directory = _scratch.FullPath;
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, FileAttributes.ReadOnly);
        }
        else
        {
            if (string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
            {
                Assert.Skip("root may write into a read-only directory.");
            }

            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        try
        {
            CliException error = await Assert.ThrowsAsync<CliException>(
                () => LocalFiles.WriteBytesAsync(path, new byte[] { 1 }, overwrite: true, TestContext.Current.CancellationToken));

            Assert.Equal(ExitCodes.Usage, error.ExitCode);
            Assert.StartsWith("Cannot write " + path + ": ", error.Message, StringComparison.Ordinal);
            Assert.Equal(new byte[] { 9 }, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
            else
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [Theory]
    [InlineData("con", true)]
    [InlineData("CON.png", true)]
    [InlineData("nul.svg", true)]
    [InlineData("com1", true)]
    [InlineData("LPT9.tar.gz", true)]
    [InlineData("aux ", true)]
    [InlineData("console.png", false)]
    [InlineData("com10", false)]
    [InlineData("autumn.png", false)]
    [InlineData("prn-list", false)]
    public void Windows_device_names_are_recognized(string fileName, bool expected) =>
        Assert.Equal(expected, LocalFiles.IsWindowsDeviceName(fileName));

    [Fact]
    public async Task A_device_name_is_refused_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Device names are reserved on Windows only.");
        string path = Path.Combine(_scratch.FullPath, "con.png");

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteBytesAsync(path, new byte[] { 1 }, overwrite: true, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Cannot write " + path + ": con is a reserved device name on Windows.", error.Message);
    }

    [Fact]
    public void The_standard_stream_help_names_every_powershell()
    {
        Assert.Equal(
            "In PowerShell, pipes and > can change non-ASCII and binary data; pass a file name instead.",
            LocalFiles.StandardStreamHelp);
    }

    // ---------------------------------------------------------------------------------------------
    // Downloads: CheckTarget, WriteStreamAsync, CopyStreamAsync, CopyToStandardOutputAsync
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_new_target_passes_the_checks_and_nothing_is_written()
    {
        string path = Path.Combine(_scratch.FullPath, "report.csv");

        LocalFiles.CheckTarget(path, overwrite: false);
        LocalFiles.CheckTarget(path, overwrite: true);

        Assert.Empty(Directory.GetFiles(_scratch.FullPath));
    }

    [Fact]
    public void An_existing_target_needs_force_and_is_left_as_it_is()
    {
        string path = Write("report.csv", [9]);

        CliException error = Assert.Throws<CliException>(() => LocalFiles.CheckTarget(path, overwrite: false));
        LocalFiles.CheckTarget(path, overwrite: true);

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(path + " already exists. Add --force to replace it.", error.Message);
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_target_name_is_refused(string path)
    {
        CliException error = Assert.Throws<CliException>(() => LocalFiles.CheckTarget(path, overwrite: true));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(LocalFiles.EmptyNameMessage, error.Message);
    }

    [Fact]
    public void A_directory_is_no_target()
    {
        CliException error = Assert.Throws<CliException>(() => LocalFiles.CheckTarget(_scratch.FullPath, overwrite: true));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Cannot write " + _scratch.FullPath + ": it is a directory.", error.Message);
    }

    [Fact]
    public void A_device_name_is_no_target_on_windows_only()
    {
        string path = Path.Combine(_scratch.FullPath, "nul.zip");

        if (OperatingSystem.IsWindows())
        {
            CliException error = Assert.Throws<CliException>(() => LocalFiles.CheckTarget(path, overwrite: false));
            Assert.Equal(ExitCodes.Usage, error.ExitCode);
            Assert.Equal("Cannot write " + path + ": nul is a reserved device name on Windows.", error.Message);
        }
        else
        {
            LocalFiles.CheckTarget(path, overwrite: false);
        }
    }

    [Fact]
    public async Task A_target_another_program_holds_open_is_refused_before_the_download_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to replace a file another program holds open.");
        string path = Write("report.csv", [9]);
        using ChunkedStream source = new([1, 2, 3]);

        using (FileStream holder = new(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            CliException check = Assert.Throws<CliException>(() => LocalFiles.CheckTarget(path, overwrite: true));
            CliException write = await Assert.ThrowsAsync<CliException>(
                () => LocalFiles.WriteStreamAsync(path, source, overwrite: true, null, Idle, TestContext.Current.CancellationToken));

            foreach (CliException error in new[] { check, write })
            {
                Assert.Equal(ExitCodes.Usage, error.ExitCode);
                Assert.Equal(path + " is open in another program, so it cannot be replaced.", error.Message);
                Assert.Equal("Close it there, or save under another name with -o <file>.", error.Hint);
            }
        }

        Assert.Equal(0, source.Reads);
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(path));
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task A_download_is_streamed_into_place_with_the_running_total_after_every_block()
    {
        byte[] body = Bytes(200_000);
        string path = Path.Combine(_scratch.FullPath, "export.zip");
        RecordingProgress progress = new();
        using MemoryStream source = new(body);

        long written = await LocalFiles.WriteStreamAsync(path, source, overwrite: false, progress, Idle, TestContext.Current.CancellationToken);

        Assert.Equal(body.Length, written);
        Assert.Equal(body, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal([81_920L, 163_840L, 200_000L], progress.Values);
        Assert.Equal(["export.zip"], Directory.GetFiles(_scratch.FullPath).Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_existing_target_is_refused_before_the_first_byte_and_replaced_with_force()
    {
        string path = Write("export.zip", [9]);
        using ChunkedStream refused = new([1, 2, 3]);
        using ChunkedStream accepted = new([1, 2], [3]);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteStreamAsync(path, refused, overwrite: false, null, Idle, TestContext.Current.CancellationToken));
        long written = await LocalFiles.WriteStreamAsync(path, accepted, overwrite: true, null, Idle, TestContext.Current.CancellationToken);

        Assert.Equal(path + " already exists. Add --force to replace it.", error.Message);
        Assert.Equal(0, refused.Reads);
        Assert.Equal(3, written);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task A_body_that_sends_nothing_for_the_idle_timeout_stops_the_download()
    {
        string path = Write("export.zip", [9]);
        using ScriptedBodyStream source = new([1, 2, 3], holdOpen: true);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteStreamAsync(
                path,
                source,
                overwrite: true,
                null,
                TimeSpan.FromMilliseconds(50),
                TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("The download stopped: no data arrived for 1 second.", error.Message);
        Assert.Equal("Run the command again.", error.Hint);
        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(path));
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task The_idle_text_names_the_timeout_in_words()
    {
        using ScriptedBodyStream source = new([], holdOpen: true);
        using MemoryStream destination = new();

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.CopyStreamAsync(source, destination, null, TimeSpan.FromMilliseconds(1_500), TestContext.Current.CancellationToken));

        Assert.Equal("The download stopped: no data arrived for 2 seconds.", error.Message);
    }

    [Fact]
    public async Task Cancelling_a_download_deletes_the_temporary_file_and_keeps_the_target()
    {
        string path = Write("export.zip", [9]);
        using ScriptedBodyStream source = new([1, 2, 3], holdOpen: true);
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => LocalFiles.WriteStreamAsync(path, source, overwrite: true, null, Idle, cancellation.Token));

        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(path));
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task A_body_that_breaks_off_is_a_server_error_not_a_write_error()
    {
        string path = Write("export.zip", [9]);
        using ScriptedBodyStream source = new(
            Bytes(1_000),
            () => new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely."));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteStreamAsync(path, source, overwrite: true, null, Idle, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("The download broke off: the connection closed before the response was complete.", error.Message);
        Assert.Equal("Run the command again.", error.Hint);
        Assert.IsType<HttpIOException>(error.InnerException);
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(path));
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task A_request_failure_while_reading_is_worded_as_the_client_words_it()
    {
        using ScriptedBodyStream source = new([], () => new HttpRequestException(HttpRequestError.ConnectionError, "Connection reset."));
        using MemoryStream destination = new();

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.CopyStreamAsync(source, destination, null, Idle, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("The download broke off: the connection could not be established.", error.Message);
        Assert.IsType<HttpRequestException>(error.InnerException);
    }

    [Fact]
    public async Task A_file_that_cannot_be_written_is_a_usage_error_with_a_hint()
    {
        string path = Path.Combine(_scratch.FullPath, "missing", "export.zip");
        using MemoryStream source = new(Bytes(10));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteStreamAsync(path, source, overwrite: false, null, Idle, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.StartsWith("Cannot write " + path + ": ", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(".", error.Message, StringComparison.Ordinal);
        Assert.Equal("Save it under another name or in another folder with -o <file>.", error.Hint);
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task A_read_only_target_is_not_replaced_and_no_temporary_file_is_left()
    {
        string path = Write("export.zip", [9]);
        string directory = _scratch.FullPath;
        using MemoryStream source = new(Bytes(10));
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, FileAttributes.ReadOnly);
        }
        else
        {
            if (string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
            {
                Assert.Skip("root may write into a read-only directory.");
            }

            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        try
        {
            CliException error = await Assert.ThrowsAsync<CliException>(
                () => LocalFiles.WriteStreamAsync(path, source, overwrite: true, null, Idle, TestContext.Current.CancellationToken));

            Assert.Equal(ExitCodes.Usage, error.ExitCode);
            Assert.StartsWith("Cannot write " + path + ": ", error.Message, StringComparison.Ordinal);
            Assert.Equal(LocalFiles.SaveElsewhereHint, error.Hint);
            Assert.Equal(new byte[] { 9 }, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
            else
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task The_check_before_the_move_sees_the_whole_flushed_temporary_file()
    {
        byte[] body = Bytes(100_000);
        string path = Path.Combine(_scratch.FullPath, "export.zip");
        using MemoryStream source = new(body);
        string? checkedPath = null;
        byte[]? checkedBytes = null;
        bool targetExisted = true;

        await LocalFiles.WriteStreamAsync(
            path,
            source,
            overwrite: false,
            null,
            Idle,
            TestContext.Current.CancellationToken,
            beforeMove: async (temporary, cancellationToken) =>
            {
                checkedPath = temporary;
                checkedBytes = await File.ReadAllBytesAsync(temporary, cancellationToken);
                targetExisted = File.Exists(path);
            });

        Assert.NotNull(checkedPath);
        Assert.True(Path.IsPathFullyQualified(checkedPath));
        Assert.StartsWith(Path.GetFullPath(path) + ".", checkedPath, StringComparison.Ordinal);
        Assert.EndsWith(".tmp", checkedPath, StringComparison.Ordinal);
        Assert.Equal(body, checkedBytes);
        Assert.False(targetExisted);
        Assert.False(File.Exists(checkedPath));
        Assert.Equal(body, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_failed_check_before_the_move_leaves_the_target_as_it_was()
    {
        string path = Write("export.zip", [9]);
        using MemoryStream source = new(Bytes(10));
        CliException refusal = new("The exported archive failed its check, so nothing was saved.", ExitCodes.InvalidData);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.WriteStreamAsync(
                path,
                source,
                overwrite: true,
                null,
                Idle,
                TestContext.Current.CancellationToken,
                beforeMove: (_, _) => Task.FromException(refusal)));

        Assert.Same(refusal, error);
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(path));
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task An_io_failure_of_the_check_before_the_move_propagates_unchanged()
    {
        string path = Path.Combine(_scratch.FullPath, "export.zip");
        using MemoryStream source = new(Bytes(10));
        IOException failure = new("The archive could not be opened.");

        IOException error = await Assert.ThrowsAsync<IOException>(
            () => LocalFiles.WriteStreamAsync(
                path,
                source,
                overwrite: false,
                null,
                Idle,
                TestContext.Current.CancellationToken,
                beforeMove: (_, _) => Task.FromException(failure)));

        Assert.Same(failure, error);
        Assert.False(File.Exists(path));
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task A_short_lock_on_the_target_is_waited_out_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The move is tried again only on Windows.");
        string path = Write("export.zip", [9]);
        byte[] body = Bytes(10);
        using MemoryStream source = new(body);
        using CancellationTokenSource release = new();
        FileStream? holder = null;
        try
        {
            using CancellationTokenRegistration registration = release.Token.Register(() => holder?.Dispose());

            await LocalFiles.WriteStreamAsync(
                path,
                source,
                overwrite: true,
                null,
                Idle,
                TestContext.Current.CancellationToken,
                beforeMove: (_, _) =>
                {
                    // Held the way a virus scanner holds a new file, and let go after 150 ms.
                    holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    release.CancelAfter(TimeSpan.FromMilliseconds(150));
                    return Task.CompletedTask;
                });
        }
        finally
        {
            holder?.Dispose();
        }

        Assert.Equal(body, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Empty(TemporaryFiles());
    }

    [Fact]
    public async Task On_unix_a_download_is_readable_by_its_owner_only()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix file modes.");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(_scratch.FullPath, "export.zip");
        string existing = Write("old.zip", [9]);
        File.SetUnixFileMode(existing, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        using MemoryStream first = new(Bytes(10));
        using MemoryStream second = new(Bytes(10));

        await LocalFiles.WriteStreamAsync(path, first, overwrite: false, null, Idle, TestContext.Current.CancellationToken);
        await LocalFiles.WriteStreamAsync(existing, second, overwrite: true, null, Idle, TestContext.Current.CancellationToken);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(existing));
    }

    [Fact]
    public async Task A_copy_returns_the_bytes_copied_and_flushes_the_destination()
    {
        byte[] body = Bytes(90_000);
        using ChunkedStream source = new(body[..10], body[10..]);
        using MemoryStream destination = new();
        RecordingProgress progress = new();

        long copied = await LocalFiles.CopyStreamAsync(source, destination, progress, Idle, TestContext.Current.CancellationToken);

        Assert.Equal(body.Length, copied);
        Assert.Equal(body, destination.ToArray());
        Assert.Equal([10L, 81_930L, 90_000L], progress.Values);
    }

    [Fact]
    public async Task A_write_failure_of_a_copy_propagates_unchanged()
    {
        IOException failure = new("Disk full.");
        using MemoryStream source = new(Bytes(10));
        using ClosedPipeStream destination = new(() => failure);

        IOException error = await Assert.ThrowsAsync<IOException>(
            () => LocalFiles.CopyStreamAsync(source, destination, null, Idle, TestContext.Current.CancellationToken));

        Assert.Same(failure, error);
    }

    [Fact]
    public async Task Text_for_a_terminal_replaces_control_characters_but_keeps_tabs_line_feeds_and_crlf()
    {
        // The bytes of "č" (C4 8D) arrive in two blocks; a lone CR ends the first block, a stray continuation byte the second.
        byte[] first = [.. Encoding.UTF8.GetBytes("key,clicks\r\nS\u001bK\a,1\t2\r"), 0xC4];
        byte[] second = [0x8D, .. Encoding.UTF8.GetBytes("\n\u0085x\ry\r\n"), 0x80];
        using ChunkedStream source = new(first, second);
        using MemoryStream standardOutput = new();

        long copied = await LocalFiles.CopyToStandardOutputAsync(
            source,
            standardOutput,
            "report",
            terminalText: true,
            null,
            Idle,
            TestContext.Current.CancellationToken);

        Assert.Equal(first.Length + second.Length, copied);
        Assert.Equal(
            "key,clicks\r\nS\uFFFDK\uFFFD,1\t2\uFFFD\u010D\n\uFFFDx\uFFFDy\r\n\uFFFD",
            Encoding.UTF8.GetString(standardOutput.ToArray()));
    }

    [Fact]
    public async Task A_carriage_return_at_the_end_of_a_block_waits_for_the_next_one()
    {
        using ChunkedStream source = new("a\r"u8.ToArray(), "\nb\r"u8.ToArray());
        using MemoryStream standardOutput = new();

        await LocalFiles.CopyToStandardOutputAsync(
            source,
            standardOutput,
            "report",
            terminalText: true,
            null,
            Idle,
            TestContext.Current.CancellationToken);

        Assert.Equal("a\r\nb\uFFFD", Encoding.UTF8.GetString(standardOutput.ToArray()));
    }

    [Fact]
    public async Task Without_a_terminal_the_bytes_go_out_unchanged()
    {
        byte[] body = [.. Encoding.UTF8.GetBytes("S\u001bK\r,\u0085"), 0xFF, 0xC4];
        using ChunkedStream source = new(body[..3], body[3..]);
        using MemoryStream standardOutput = new();

        await LocalFiles.CopyToStandardOutputAsync(
            source,
            standardOutput,
            "report",
            terminalText: false,
            null,
            Idle,
            TestContext.Current.CancellationToken);

        Assert.Equal(body, standardOutput.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_closed_standard_output_is_a_server_error_with_one_shared_text(bool terminalText)
    {
        using MemoryStream source = new(Bytes(10));
        using ClosedPipeStream standardOutput = new(() => new IOException("The pipe is being closed."));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => LocalFiles.CopyToStandardOutputAsync(
                source,
                standardOutput,
                "report",
                terminalText,
                null,
                Idle,
                TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("Cannot write the report to standard output: The pipe is being closed.", error.Message);
        Assert.Equal("Check that the program or file that receives the report is still there.", error.Hint);
        Assert.IsType<IOException>(error.InnerException);
    }

    [Fact]
    public void The_reason_of_a_closed_standard_output_is_sanitized_and_ends_with_one_period()
    {
        CliException error = LocalFiles.StandardOutputFailed("feed", new IOException(" Broken\u001b pipe. "));

        Assert.Equal("Cannot write the feed to standard output: Broken\uFFFD pipe.", error.Message);
        Assert.Equal("Check that the program or file that receives the feed is still there.", error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
    }

    [Theory]
    [InlineData("kyberware-export-acme-20261205.zip", ".zip", "kyberware-export-acme-20261205.zip")]
    [InlineData("Export_1.ZIP", ".zip", "Export_1.ZIP")]
    [InlineData("report.csv", ".csv", "report.csv")]
    [InlineData("report.csv", ".zip", null)]
    [InlineData("git.cmd", ".zip", null)]
    [InlineData("export.zip.cmd", ".zip", null)]
    [InlineData(".zip", ".zip", null)]
    [InlineData(".hidden.zip", ".zip", null)]
    [InlineData("con.zip", ".zip", null)]
    [InlineData("LPT1.zip", ".zip", null)]
    [InlineData("Nul.Zip", ".zip", null)]
    [InlineData("my export.zip", ".zip", null)]
    [InlineData("../export.zip", ".zip", null)]
    [InlineData("dir\\export.zip", ".zip", null)]
    [InlineData("exp\u00F6rt.zip", ".zip", null)]
    [InlineData("", ".zip", null)]
    [InlineData(null, ".zip", null)]
    public void A_suggested_file_name_is_used_only_when_it_is_safe(string? suggested, string extension, string? expected) =>
        Assert.Equal(expected, LocalFiles.SafeFileName(suggested, extension));

    [Fact]
    public void A_suggested_file_name_may_have_128_characters_but_not_129()
    {
        string longest = new string('a', 124) + ".zip";
        string tooLong = new string('a', 125) + ".zip";

        Assert.Equal(longest, LocalFiles.SafeFileName(longest, ".zip"));
        Assert.Null(LocalFiles.SafeFileName(tooLong, ".zip"));
    }

    /// <summary>A generous idle timeout for the downloads that do not test it.</summary>
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(1);

    /// <summary>A body of printable ASCII bytes, so terminal-safe copies leave it as it is.</summary>
    private static byte[] Bytes(int count)
    {
        byte[] bytes = new byte[count];
        for (int i = 0; i < count; i++)
        {
            bytes[i] = (byte)('a' + (i % 26));
        }

        return bytes;
    }

    /// <summary>The temporary files left in the scratch directory.</summary>
    private string[] TemporaryFiles() => Directory.GetFiles(_scratch.FullPath, "*.tmp");

    public void Dispose() => _scratch.Dispose();

    private static Stream NoStdin() => throw new InvalidOperationException("Standard input must not be read.");

    private string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(_scratch.FullPath, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
