using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Exports;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Workspaces;

namespace Kyberware.Cli.Commands.Export;

/// <summary>
/// <c>kyberware export</c>: downloads the workspace of the credential in use as one ZIP archive
/// (<c>GET /api/v1/exports/tenant</c>): its settings, links, installs, attributions, abuse reports and audit
/// log. It needs an owner key with <c>keys:write</c>.
/// </summary>
/// <remarks>
/// <para>
/// The archive is saved under the server's file name in the current directory, inside the directory
/// <c>-o</c> names, or as the file <c>-o</c> names. It is streamed into a temporary file beside the target,
/// checked (<see cref="ExportArchiveCheck"/>) and only then moved into place, so a failed check, a broken
/// download or Ctrl+C never replaces a good archive. On Linux and macOS the file is readable by its owner
/// only: it holds personal data.
/// </para>
/// <para>
/// <c>-o -</c> streams the archive to standard output without checking it (the bytes cannot be read back),
/// for piping into storage; never to a terminal and never with a machine format.
/// </para>
/// </remarks>
internal sealed class ExportCommand
{
    /// <summary>How long the archive may send nothing before the download stops.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);

    /// <summary>The help text of <c>-o, --file</c>.</summary>
    internal const string FileDescription =
        "Where to save the archive: a file, or a directory to save it in under the server's file name. - writes it to standard output"
        + " without checking it. Default: the server's file name in the current directory. " + LocalFiles.StandardStreamHelp;

    /// <summary>What the archive is in the failure text of standard output.</summary>
    private const string Thing = "archive";

    /// <summary>The progress text while the archive is checked.</summary>
    private const string CheckingText = "Checking the archive";

    /// <summary>The longest media type the failure for an answer that is not a ZIP archive repeats.</summary>
    private const int MaxMediaTypeLength = 100;

    /// <summary><c>-o, --file</c>.</summary>
    private readonly Option<string?> _file = new("--file", "-o")
    {
        Description = FileDescription,
        HelpName = "path|-",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--force</c>.</summary>
    private readonly Option<bool> _force = new("--force")
    {
        Description = "Replace the file when it exists.",
    };

    /// <summary>Adds the options and the action to <c>kyberware export</c>.</summary>
    /// <param name="command">The <c>export</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    public static void Configure(Command command, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(services);

        ExportCommand export = new();
        command.Options.Add(export._file);
        command.Options.Add(export._force);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => export.RunAsync(context, token), cancellationToken);
        });
    }

    /// <summary>The failure for an answer that is not a ZIP archive, or <see langword="null"/> when it is one.</summary>
    /// <param name="mediaType">The media type of the answer without its parameters, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.ServerError"/>, or <see langword="null"/>.</returns>
    internal static CliException? NotZip(string? mediaType)
    {
        if (string.Equals(mediaType?.Trim(), ExportApi.ZipMediaType, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string sent = string.IsNullOrWhiteSpace(mediaType) ? "no content type" : TerminalText.Reveal(mediaType.Trim());
        if (sent.Length > MaxMediaTypeLength)
        {
            sent = sent[..MaxMediaTypeLength];
        }

        return new CliException(
            "The server did not answer with a ZIP archive (it sent " + sent + ").",
            ExitCodes.ServerError,
            KyberwareApiClient.ServerAddressHint);
    }

    /// <summary>Downloads, checks and saves the archive.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string? file = parse.GetValue(_file);
        bool force = parse.GetValue(_force);
        bool toStandardOutput = string.Equals(file, LocalFiles.StandardStream, StringComparison.Ordinal);
        CheckOptions(context, file, force, toStandardOutput);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);

        // With -o - standard output holds the archive alone, so the client's wait notices go to standard error.
        KyberwareApiClient api = context.CreateApiClient(profile, noticesToStandardError: toStandardOutput);

        List<string> notes = [];
        ExportArchive? archive = null;
        string target;
        long bytes;
        try
        {
            // Declared first, so it is disposed last: the progress line is cleared before any other line.
            using DownloadProgress progress = new(context.Stderr, show: !context.Environment.IsErrorRedirected, context.Clock);
            await using ApiDownload download = await DownloadAsync(api, cancellationToken);
            if (NotZip(download.MediaType) is { } notZip)
            {
                throw notZip;
            }

            if (toStandardOutput)
            {
                // Unchecked: the bytes cannot be read back. No status line, which would land in the archive.
                await using Stream output = context.OpenStandardOutput();
                await LocalFiles.CopyToStandardOutputAsync(
                    download.Body,
                    output,
                    Thing,
                    terminalText: false,
                    progress,
                    IdleTimeout,
                    cancellationToken);
                return ExitCodes.Success;
            }

            target = ExportFileName.Target(file, download.FileName(ExportFileName.Extension), context.Now);
            bytes = await LocalFiles.WriteStreamAsync(
                target,
                download.Body,
                force,
                progress,
                IdleTimeout,
                cancellationToken,
                async (temporary, token) =>
                {
                    progress.Show(CheckingText);
                    archive = await ExportArchiveCheck.RunAsync(temporary, notes.Add, token);
                });
        }
        finally
        {
            // Written after the progress line is cleared, so a line never lands inside a frame.
            if (context.Verbose)
            {
                foreach (string note in notes)
                {
                    context.WriteVerbose(note);
                }
            }
        }

        Write(context, target, bytes, archive ?? throw new InvalidOperationException("The archive was saved without its check."));
        return ExitCodes.Success;
    }

    /// <summary>The checks of the options that need no server, in the order of the spec.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="file">The value of <c>-o</c>, or <see langword="null"/>.</param>
    /// <param name="force">Whether <c>--force</c> was given.</param>
    /// <param name="toStandardOutput">Whether <c>-o</c> is <c>-</c>.</param>
    /// <exception cref="CliException">A check failed (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static void CheckOptions(CliContext context, string? file, bool force, bool toStandardOutput)
    {
        if (file is not null && string.IsNullOrWhiteSpace(file))
        {
            throw new CliException(
                "Name the file with -o, or leave -o out to save the archive under the server's file name.",
                ExitCodes.Usage);
        }

        if (toStandardOutput && context.IsMachineFormat)
        {
            throw new CliException(
                "-o - writes the archive to standard output, so it cannot be combined with --json or --output.",
                ExitCodes.Usage);
        }

        if (toStandardOutput && !context.Environment.IsOutputRedirected)
        {
            throw new CliException("ZIP bytes would garble the terminal. Save them with -o <file>.", ExitCodes.Usage);
        }

        if (file is null || toStandardOutput)
        {
            return;
        }

        if (ExportFileName.NamesDirectory(file))
        {
            // A directory to save in: it has to exist; the file in it is checked before the first byte.
            if (!Directory.Exists(file))
            {
                throw MissingDirectory(file, Path.TrimEndingDirectorySeparator(file));
            }

            return;
        }

        string? directory = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            throw MissingDirectory(file, directory);
        }

        LocalFiles.CheckTarget(file, force);
    }

    /// <summary>The failure for a target whose directory does not exist.</summary>
    /// <param name="file">The value of <c>-o</c>.</param>
    /// <param name="directory">The directory, as typed.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException MissingDirectory(string file, string directory)
    {
        string shown;
        try
        {
            shown = Path.GetFullPath(directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            shown = directory;
        }

        return new CliException(
            "Cannot write " + file + ": the directory " + shown + " does not exist.",
            ExitCodes.Usage,
            LocalFiles.SaveElsewhereHint);
    }

    /// <summary>Requests the archive. While another export of the workspace runs, the server refuses it, so a rate limit is waited out.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The download, which the caller disposes.</returns>
    /// <exception cref="CliException">
    /// The key may not export the workspace (<see cref="AccessDenied.ExportWorkspace"/>), or the server no longer
    /// has it (M11).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server failed the request for another reason, for example 429.</exception>
    private static async Task<ApiDownload> DownloadAsync(KyberwareApiClient api, CancellationToken cancellationToken)
    {
        try
        {
            return await ApiDownload.GetAsync(api, ExportApi.Tenant, null, ExportApi.Accept, cancellationToken, retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ExportWorkspace(ex);
        }
        catch (KyberwareApiException ex) when (ex.IsNotFound)
        {
            throw WorkspaceProblems.OwnGone(ex);
        }
    }

    /// <summary>
    /// Reports the saved archive: <c>✓ Workspace &lt;slug&gt; exported to &lt;file&gt; (&lt;size&gt;).</c>, a warning
    /// for an export layout the CLI does not know, then in a table the rows of each file and what the archive
    /// does not hold; in JSON and YAML the <see cref="ExportResult"/>; in CSV <c>file,entry,rows</c>.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="target">The path the archive was saved to.</param>
    /// <param name="bytes">The size of the archive.</param>
    /// <param name="archive">The checked archive.</param>
    private static void Write(CliContext context, string target, long bytes, ExportArchive archive)
    {
        IOutputWriter output = context.Output;
        string slug = TerminalText.Reveal(archive.Manifest.TenantSlug);
        output.Success("Workspace " + slug + " exported to " + target + " (" + DisplayFormat.Bytes(bytes) + ").");

        string version = archive.Manifest.SchemaVersion;
        if (!string.Equals(version, ExportArchiveCheck.KnownSchemaVersion, StringComparison.Ordinal))
        {
            output.Warning(
                "The archive uses export layout " + TerminalText.Reveal(version) + "; this CLI knows layout "
                    + ExportArchiveCheck.KnownSchemaVersion + ". Its row counts were checked all the same.");
        }

        switch (output.Format)
        {
            case OutputFormat.Table:
                output.WriteSection(
                    "Rows in the archive",
                    [.. archive.Entries.Select(entry => (ExportWords.Label(entry.Name), (string?)DisplayFormat.Count(entry.Rows)))]);
                IReadOnlyList<string> phrases = ExportWords.Omissions(archive.Manifest.Omissions, version);
                if (phrases.Count > 0)
                {
                    output.Info("Not in the archive: " + ExportWords.Join(phrases) + ".");
                }

                if (ExportWords.OmitsRawClicks(archive.Manifest.Omissions))
                {
                    output.Info("The raw clicks are not in it either; `kyberware stats export` saves reports of them as CSV.");
                }

                break;
            case OutputFormat.Csv:
                output.WriteList(
                    archive.Entries,
                    [
                        new Column<ExportEntry>("file", _ => target),
                        new Column<ExportEntry>("entry", entry => entry.Name),
                        new Column<ExportEntry>("rows", entry => entry.Rows.ToString(CultureInfo.InvariantCulture)),
                    ]);
                break;
            default:
                output.WriteObject(new ExportResult(target, bytes, archive.Manifest));
                break;
        }
    }
}
