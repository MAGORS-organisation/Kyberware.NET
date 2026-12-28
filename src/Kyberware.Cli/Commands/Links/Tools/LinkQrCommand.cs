using System.CommandLine;
using System.Globalization;
using System.Text;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// <c>kyberware links qr &lt;link&gt;</c>: fetches the QR image of a link from the edge and saves it
/// as an SVG or PNG file, or writes it to standard output with <c>-o -</c>.
/// </summary>
/// <remarks>
/// The image comes from the link's <c>qr_url</c> on the edge, a different service at the link host,
/// through <see cref="AnonymousDownloader"/>: the API key is never sent there. The edge does not look
/// the link up, it encodes <c>https://&lt;host&gt;/&lt;slug&gt;</c> for any valid slug on an active
/// domain, so the link is resolved through the API first.
/// </remarks>
internal sealed class LinkQrCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description = "Save the QR code of a link as an SVG or PNG file.";

    /// <summary>The largest image accepted from the edge.</summary>
    public const long MaxImageBytes = 10L * 1024 * 1024;

    /// <summary>The smallest <c>--size</c>.</summary>
    public const int MinSize = 64;

    /// <summary>The largest <c>--size</c>.</summary>
    public const int MaxSize = 2048;

    /// <summary>The SVG format.</summary>
    public const string Svg = "svg";

    /// <summary>The PNG format.</summary>
    public const string Png = "png";

    /// <summary>The media type of an SVG image.</summary>
    private const string SvgMediaType = "image/svg+xml";

    /// <summary>The media type of a PNG image.</summary>
    private const string PngMediaType = "image/png";

    /// <summary>The hint of every failure that shows only with the answer itself.</summary>
    private const string VerboseHint = "Run again with --verbose to see the answer.";

    /// <summary>What the image is in the failure text of standard output.</summary>
    private const string StandardOutputThing = "QR code";

    /// <summary>The wait named when a rate limit answer carries no <c>Retry-After</c>: the edge counts per minute.</summary>
    private static readonly TimeSpan DefaultRateLimitWait = TimeSpan.FromMinutes(1);

    /// <summary>The <c>&lt;link&gt;</c> argument.</summary>
    private readonly Argument<string?> _link = LinkOptionFactory.LinkArgument();

    /// <summary><c>--domain</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);

    /// <summary><c>-o, --file</c>.</summary>
    private readonly Option<string?> _file = new("--file", "-o")
    {
        Description = "Where to save the image; - writes it to standard output. Default: <slug>.<format> in the current directory. "
            + "In PowerShell before 7.4, > damages binary output, so use -o <file>.",
        HelpName = "path|-",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--format</c>.</summary>
    private readonly Option<string?> _format = new("--format")
    {
        Description = "The image format: svg or png. Default: from the file name, else svg.",
        HelpName = "svg|png",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--size</c>.</summary>
    private readonly Option<int?> _size = new("--size")
    {
        Description = "The size of the image in pixels, from 64 to 2048. Default: 512. "
            + "A PNG can be smaller, because each square of the code has the same whole number of pixels.",
        HelpName = "pixels",
    };

    /// <summary><c>--ecc</c>.</summary>
    private readonly Option<string?> _ecc = new("--ecc")
    {
        Description = "The error correction level: L, M, Q or H.",
        HelpName = "L|M|Q|H",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--no-logo</c>.</summary>
    private readonly Option<bool> _noLogo = new("--no-logo")
    {
        Description = "Leave out the logo of the domain in the middle of an SVG image.",
    };

    /// <summary><c>--force</c>.</summary>
    private readonly Option<bool> _force = new("--force")
    {
        Description = "Replace the file when it exists.",
    };

    /// <summary><c>--edge-url</c>.</summary>
    private readonly Option<string?> _edgeUrl = new("--edge-url")
    {
        Description = "Send the request to this address with the link host in the Host header; for local test setups.",
        HelpName = "url",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary>Builds the command; the instance holds its options.</summary>
    private LinkQrCommand()
    {
    }

    /// <summary>Builds <c>kyberware links qr</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new LinkQrCommand().Build(services);
    }

    /// <summary>The file name used when <c>-o</c> is not given: <c>&lt;slug&gt;.&lt;format&gt;</c>.</summary>
    /// <param name="slug">The slug of the link.</param>
    /// <param name="format">The image format.</param>
    /// <returns>The file name, relative to the current directory.</returns>
    /// <exception cref="CliException">
    /// The slug is a Windows device name such as <c>con</c>, on every operating system so that scripts
    /// behave alike (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    internal static string DefaultFileName(string slug, string format)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentNullException.ThrowIfNull(format);

        if (LocalFiles.IsWindowsDeviceName(slug))
        {
            throw new CliException(
                "Name the file with -o, because " + slug + " is a reserved file name on Windows.",
                ExitCodes.Usage);
        }

        return slug + "." + format;
    }

    /// <summary>
    /// The format of the image: <c>--format</c>, else the extension of the file name (<c>.png</c> or
    /// <c>.svg</c>), else SVG.
    /// </summary>
    /// <param name="format">The value of <c>--format</c>, or <see langword="null"/>.</param>
    /// <param name="file">The value of <c>-o</c>, or <see langword="null"/>.</param>
    /// <returns><see cref="Svg"/> or <see cref="Png"/>.</returns>
    /// <exception cref="CliException">
    /// The format is not svg or png, or the file name names the other format (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    internal static string ResolveFormat(string? format, string? file)
    {
        string extension = file is null || string.Equals(file, LocalFiles.StandardStream, StringComparison.Ordinal)
            ? string.Empty
            : Path.GetExtension(file);
        string? fromName = extension.ToLowerInvariant() switch
        {
            ".png" => Png,
            ".svg" => Svg,
            _ => null,
        };

        if (format is null)
        {
            return fromName ?? Svg;
        }

        string chosen = format.Trim().ToLowerInvariant();
        if (chosen is not (Svg or Png))
        {
            throw new CliException("--format must be svg or png.", ExitCodes.Usage);
        }

        if (fromName is not null && !string.Equals(fromName, chosen, StringComparison.Ordinal))
        {
            throw new CliException(
                "The file name ends in " + extension + ", but --format is " + chosen + ".",
                ExitCodes.Usage);
        }

        return chosen;
    }

    /// <summary>
    /// The address the image is fetched from: the link's <c>qr_url</c> with the query of the options,
    /// sent to <c>--edge-url</c> instead of the link host when given.
    /// </summary>
    /// <param name="qrUrl">The link's <c>qr_url</c>.</param>
    /// <param name="edge">The <c>--edge-url</c> address, or <see langword="null"/>.</param>
    /// <param name="format">The image format.</param>
    /// <param name="size">The size, or <see langword="null"/>.</param>
    /// <param name="ecc">The error correction level in upper case, or <see langword="null"/>.</param>
    /// <param name="noLogo">Whether <c>--no-logo</c> was given.</param>
    /// <returns>The absolute address: scheme, host and port of the edge, path and query of <paramref name="qrUrl"/>.</returns>
    /// <exception cref="CliException">The server sent a <c>qr_url</c> that is not an absolute address.</exception>
    internal static Uri BuildUrl(string qrUrl, Uri? edge, string format, int? size, string? ecc, bool noLogo)
    {
        ArgumentNullException.ThrowIfNull(qrUrl);
        ArgumentNullException.ThrowIfNull(format);

        if (!Uri.TryCreate(qrUrl, UriKind.Absolute, out Uri? qr)
            || qr.Scheme is not ("http" or "https"))
        {
            throw new CliException(
                "The server named a QR address that is not an absolute HTTP or HTTPS URL: " + qrUrl + ".",
                ExitCodes.ServerError);
        }

        string origin = (edge ?? qr).GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
        string pathAndQuery = qr.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped);

        StringBuilder builder = new(origin);
        builder.Append(pathAndQuery);
        builder.Append(pathAndQuery.Contains('?', StringComparison.Ordinal) ? '&' : '?');
        builder.Append("format=").Append(format);
        if (size is int pixels)
        {
            builder.Append("&size=").Append(pixels.ToString(CultureInfo.InvariantCulture));
        }

        if (ecc is not null)
        {
            builder.Append("&ecc=").Append(ecc);
        }

        if (noLogo)
        {
            builder.Append("&logo=0");
        }

        return new Uri(builder.ToString(), UriKind.Absolute);
    }

    /// <summary>Adds the arguments, options and action to a new command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private Command Build(CliServices services)
    {
        Command command = new("qr", Description);
        command.Arguments.Add(_link);
        command.Options.Add(_domain);
        command.Options.Add(_file);
        command.Options.Add(_format);
        command.Options.Add(_size);
        command.Options.Add(_ecc);
        command.Options.Add(_noLogo);
        command.Options.Add(_force);
        command.Options.Add(_edgeUrl);

        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, parse, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Runs the command.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="cancellationToken">Cancels the requests and the write.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, ParseResult parse, CancellationToken cancellationToken)
    {
        string? file = parse.GetValue(_file);
        bool toStandardOutput = string.Equals(file, LocalFiles.StandardStream, StringComparison.Ordinal);
        if (file is not null && string.IsNullOrWhiteSpace(file))
        {
            throw new CliException("Name the file with -o, or leave -o out to save <slug>.<format>.", ExitCodes.Usage);
        }

        if (toStandardOutput && context.IsMachineFormat)
        {
            throw new CliException(
                "-o - writes the image to standard output, so it cannot be combined with --json or --output.",
                ExitCodes.Usage);
        }

        string format = ResolveFormat(parse.GetValue(_format), file);
        int? size = parse.GetValue(_size);
        if (size is < MinSize or > MaxSize)
        {
            throw new CliException("--size must be between 64 and 2048 pixels.", ExitCodes.Usage);
        }

        string? ecc = ParseEcc(parse.GetValue(_ecc));
        Uri? edge = ParseEdgeUrl(parse.GetValue(_edgeUrl));
        bool force = parse.GetValue(_force);

        if (toStandardOutput && format == Png && !context.Environment.IsOutputRedirected)
        {
            throw new CliException("PNG bytes would garble the terminal. Save them with -o <file>.png.", ExitCodes.Usage);
        }

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);

        // With -o - standard output holds the image alone, so the client's wait notices go to standard error.
        KyberwareApiClient api = context.CreateApiClient(profile, noticesToStandardError: toStandardOutput);
        DomainResolver domains = new(api);
        ResolvedLink resolved = await new LinkResolver(api, domains).ResolveAsync(
            parse.GetValue(_link) ?? string.Empty,
            parse.GetValue(_domain),
            cancellationToken);
        LinkResponse link = resolved.Link;

        string path = file ?? DefaultFileName(link.Slug, format);
        if (!toStandardOutput && !force && File.Exists(path))
        {
            throw new CliException(path + " already exists. Add --force to replace it.", ExitCodes.Usage);
        }

        string encodedUrl = "https://" + link.Host + "/" + link.Slug;
        if (LinkStatus.ServeWarning(link, context.Now, context.LocalTimeZone) is { } serve)
        {
            context.Output.Warning(serve + " The QR code still encodes " + encodedUrl + ".");
        }

        if (LinkStatus.DomainWarning(await domains.TryGetAsync(link.DomainId, cancellationToken)) is { } switchedOff)
        {
            context.Output.Warning(switchedOff);
        }

        Uri url = BuildUrl(link.QrUrl, edge, format, size, ecc, parse.GetValue(_noLogo));
        DownloadResult answer = await DownloadAsync(context, url, edge is null ? null : link.Host, format, link.Host, cancellationToken);
        byte[] image = EnsureImage(answer, format, url, link.Host);

        if (toStandardOutput)
        {
            // No status line at all: in the table format it would land in the image on standard output.
            await using Stream output = context.OpenStandardOutput();
            try
            {
                await output.WriteAsync(image, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }
            catch (IOException ex)
            {
                // The reader of a pipe went away before it read the image.
                throw LocalFiles.StandardOutputFailed(StandardOutputThing, ex);
            }

            return ExitCodes.Success;
        }

        await LocalFiles.WriteBytesAsync(path, image, force, cancellationToken);

        int? width = format == Png && PngHeader.TryReadWidth(image, out int pixels) ? pixels : null;
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new QrResult
            {
                LinkId = link.Id,
                ShortUrl = link.ShortUrl,
                QrUrl = link.QrUrl,
                EncodedUrl = encodedUrl,
                File = path,
                Format = format,
                Size = size,
                Width = width,
                Bytes = image.LongLength,
            });
        }
        else
        {
            string kind = format == Svg
                ? "(SVG)"
                : width is int known ? "(PNG, " + known.ToString(CultureInfo.InvariantCulture) + " px wide)" : "(PNG)";
            context.Output.Success("QR code for " + LinkDisplay.ShortLink(link) + " saved to " + path + " " + kind + ".");
        }

        return ExitCodes.Success;
    }

    /// <summary>Fetches the image without any credential.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="url">The address of the image.</param>
    /// <param name="hostHeader">The <c>Host</c> header for <c>--edge-url</c>, or <see langword="null"/>.</param>
    /// <param name="format">The image format, for the <c>Accept</c> header.</param>
    /// <param name="linkHost">The link host, for the hint.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The answer, whatever its status.</returns>
    /// <exception cref="CliException">The edge could not be reached, or its answer is too large (exit code <see cref="ExitCodes.ServerError"/>).</exception>
    private static async Task<DownloadResult> DownloadAsync(
        CliContext context,
        Uri url,
        string? hostHeader,
        string format,
        string linkHost,
        CancellationToken cancellationToken)
    {
        AnonymousDownloader downloader = new(context.HttpClients(), context.Verbose ? context.WriteVerbose : null);
        try
        {
            return await downloader.GetAsync(
                url,
                hostHeader,
                format == Png ? PngMediaType : SvgMediaType,
                MaxImageBytes,
                cancellationToken);
        }
        catch (CliException ex) when (ex.InnerException is not null)
        {
            // No answer at all: the edge may run elsewhere in a local setup.
            throw new CliException(ex.Message, ex.ExitCode, EdgeHint(linkHost), ex.InnerException);
        }
    }

    /// <summary>Checks the answer of the edge and returns the image.</summary>
    /// <param name="answer">The answer.</param>
    /// <param name="format">The image format asked for.</param>
    /// <param name="url">The address the request went to, for the edge's name.</param>
    /// <param name="linkHost">The link host, for the hint.</param>
    /// <returns>The image bytes.</returns>
    /// <exception cref="CliException">The edge did not answer with an image of the format asked for.</exception>
    private static byte[] EnsureImage(DownloadResult answer, string format, Uri url, string linkHost)
    {
        switch (answer.StatusCode)
        {
            case 200:
                string expected = format == Png ? PngMediaType : SvgMediaType;
                if (string.Equals(answer.MediaType, expected, StringComparison.OrdinalIgnoreCase))
                {
                    return answer.Body;
                }

                throw new CliException("The edge did not answer with a QR image.", ExitCodes.ServerError, VerboseHint);
            case 400:
                throw new CliException(
                    answer.Problem?.Detail ?? answer.Problem?.Title ?? "The edge refused the request.",
                    ExitCodes.InvalidData);
            case 404:
                throw new CliException(
                    "The edge at " + url.Authority + " does not serve QR codes for this link: it does not know the domain "
                        + "or the domain is switched off.",
                    ExitCodes.NotFound,
                    EdgeHint(linkHost));
            case 429:
                throw new CliException(
                    "The edge's rate limit for QR codes was reached. Try again in "
                        + ProblemTranslator.FormatWait(answer.RetryAfter ?? DefaultRateLimitWait) + ".",
                    ExitCodes.ServerError);
            default:
                throw new CliException(
                    "The edge answered with HTTP " + answer.StatusCode.ToString(CultureInfo.InvariantCulture) + ".",
                    ExitCodes.ServerError,
                    VerboseHint);
        }
    }

    /// <summary>The hint for an edge that does not serve the link or cannot be reached.</summary>
    /// <param name="linkHost">The link host.</param>
    /// <returns>The hint.</returns>
    private static string EdgeHint(string linkHost) =>
        "`kyberware domains get " + linkHost + "` shows whether the domain is switched on; for a local setup add --edge-url <address>.";

    /// <summary>Reads <c>--ecc</c>.</summary>
    /// <param name="value">The value as typed, or <see langword="null"/>.</param>
    /// <returns>The level in upper case, or <see langword="null"/> when none was given.</returns>
    /// <exception cref="CliException">The value is not L, M, Q or H (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static string? ParseEcc(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string level = value.Trim().ToUpperInvariant();
        return level is "L" or "M" or "Q" or "H"
            ? level
            : throw new CliException("--ecc must be L, M, Q or H.", ExitCodes.Usage);
    }

    /// <summary>Reads <c>--edge-url</c>.</summary>
    /// <param name="value">The value as typed, or <see langword="null"/>.</param>
    /// <returns>The address, or <see langword="null"/> when none was given.</returns>
    /// <exception cref="CliException">
    /// The value is not an absolute http or https address without a user name (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    private static Uri? ParseEdgeUrl(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? edge)
            && edge.Scheme is "http" or "https"
            && string.IsNullOrEmpty(edge.UserInfo))
        {
            return edge;
        }

        throw new CliException(
            "--edge-url must be an absolute http or https address, for example http://localhost:8080.",
            ExitCodes.Usage);
    }
}
