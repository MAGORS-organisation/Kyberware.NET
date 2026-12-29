using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// <c>kyberware links import &lt;file|-&gt;</c>: creates many links from an NDJSON or CSV file through
/// <c>POST /api/v1/links/bulk</c>, reports the result of every row, and resumes a stopped import from
/// its report. With <c>--from firebase</c> the file is an export of Firebase Dynamic Links.
/// </summary>
/// <remarks>
/// The result of every row is written on every outcome, also after a stop or Ctrl+C, before the error
/// is reported; so is the report, which a stopped import writes to a file of its own when
/// <c>--report</c> was not given.
/// </remarks>
internal sealed class LinkImportCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description = "Create many links from an NDJSON or CSV file.";

    /// <summary>The largest input read.</summary>
    public const long MaxInputBytes = 256L * 1024 * 1024;

    /// <summary>The longest line the server accepts for one row (256 KiB characters).</summary>
    public const int MaxLineLength = 256 * 1024;

    /// <summary>The default <c>--batch-size</c>.</summary>
    public const int DefaultBatchSize = 500;

    /// <summary>The largest <c>--batch-size</c>, the server's default row cap.</summary>
    public const int MaxBatchSize = 10_000;

    /// <summary>The most tags a link may carry, counted as the server counts them.</summary>
    private const int MaxTags = 32;

    /// <summary>The longest tag.</summary>
    private const int MaxTagLength = 64;

    /// <summary>The value of <c>--from</c> for an export of Firebase Dynamic Links.</summary>
    private const string Firebase = "firebase";

    /// <summary>The most refs listed in the message about unknown results.</summary>
    private const int MaxListedRefs = 10;

    /// <summary>The field of the target among the URLs the server checks.</summary>
    private const string TargetField = "target_url";

    /// <summary>The field of the expired URL among the URLs the server checks.</summary>
    private const string ExpiredUrlField = "expired_url";

    /// <summary>How a row line is written: compact, without escaping text that JSON does not require to escape.</summary>
    private static readonly JsonSerializerOptions LineOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The columns of the table of rows that need attention.</summary>
    private static readonly Column<ImportRowResult>[] TableColumns =
    [
        new("Row", result => result.Row.ToString(CultureInfo.InvariantCulture), AlignRight: true),
        new("Ref", result => result.Ref),
        new("Status", result => result.Status),
        new("Detail", result => result.Detail),
    ];

    /// <summary>The columns of the CSV format: one record per row.</summary>
    private static readonly Column<ImportRowResult>[] CsvColumns =
    [
        new("row", result => result.Row.ToString(CultureInfo.InvariantCulture)),
        new("ref", result => result.Ref),
        new("status", result => result.Status),
        new("id", result => result.Id),
        new("short_url", result => result.ShortUrl),
        new("error", result => result.Error),
        new("detail", result => result.Detail),
    ];

    /// <summary>The <c>&lt;file&gt;</c> argument.</summary>
    private readonly Argument<string> _file = new("file")
    {
        Description = "The NDJSON or CSV file, one link per row; - reads standard input. " + LocalFiles.StandardStreamHelp,
    };

    /// <summary><c>--format</c>.</summary>
    private readonly Option<string?> _format = new("--format")
    {
        Description = "The format of the file: ndjson or csv. Default: from the file name (.ndjson, .jsonl, .csv); required for -. "
            + "With --from it is always csv, and you can leave this option out.",
        HelpName = "ndjson|csv",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--from</c>.</summary>
    private readonly Option<string?> _from = new("--from")
    {
        Description = "The service that wrote the file. firebase: a CSV file of the Firebase Dynamic Links export from Google Takeout. "
            + "Make the export before Google ends the service on January 11, 2027. "
            + "Links that an app or the REST API made are in it only when you select them under Advanced.",
        HelpName = Firebase,
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--activate-archived</c>.</summary>
    private readonly Option<bool> _activateArchived = new("--activate-archived")
    {
        Description = "With --from firebase: import the archived links switched on. Default: switched off.",
    };

    /// <summary><c>--domain</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(
        "The domain of the rows that name none, by host or id. Default: the default domain; with --from the domain of the short links.");

    /// <summary><c>--template</c>.</summary>
    private readonly Option<string?> _template = LinkOptionFactory.Template();

    /// <summary><c>--tag</c>.</summary>
    private readonly Option<string[]> _tag = LinkOptionFactory.Tag();

    /// <summary><c>--batch-size</c>.</summary>
    private readonly Option<int?> _batchSize = new("--batch-size")
    {
        Description = "The most rows per request, from 1 to 10000. Default: 500.",
        HelpName = "n",
    };

    /// <summary><c>--dry-run</c>.</summary>
    private readonly Option<bool> _dryRun = new("--dry-run")
    {
        Description = "Check every row without creating any link.",
    };

    /// <summary><c>--report</c>.</summary>
    private readonly Option<string?> _report = new("--report")
    {
        Description = "Write the result of every row to this NDJSON file, which --resume reads.",
        HelpName = "path",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--force</c>.</summary>
    private readonly Option<bool> _force = new("--force")
    {
        Description = "Replace the --report file when it exists.",
    };

    /// <summary><c>--resume</c>.</summary>
    private readonly Option<string?> _resume = new("--resume")
    {
        Description = "Skip the rows an earlier run created, as its report lists them; - reads the report from standard input. "
            + "Rows without a ref are numbered, so give every row a ref when you change the file between runs. "
            + LocalFiles.StandardStreamHelp,
        HelpName = "report",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--retry-unknown</c>.</summary>
    private readonly Option<bool> _retryUnknown = new("--retry-unknown")
    {
        Description = "With --resume: send the rows whose earlier result is unknown again. Check first that they were not created. "
            + "Not needed with --from: the command then looks for their links itself.",
    };

    /// <summary>Builds the command; the instance holds its options.</summary>
    private LinkImportCommand()
    {
        _template.Description = "The template (campaign) of the rows that name none, by name or id.";
        _tag.Description = "A tag added to every row. Repeat the option or separate tags with commas.";
    }

    /// <summary>Builds <c>kyberware links import</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new LinkImportCommand().Build(services);
    }

    /// <summary>"1 row …" or "n rows …" with the verb that fits.</summary>
    /// <param name="count">The number of rows.</param>
    /// <param name="singular">The rest of the phrase after "1 row".</param>
    /// <param name="plural">The rest of the phrase after "n rows".</param>
    /// <returns>The phrase.</returns>
    internal static string Rows(int count, string singular, string plural) =>
        count == 1
            ? "1 row " + singular
            : count.ToString(CultureInfo.InvariantCulture) + " rows " + plural;

    /// <summary>A path for a command line: quoted when it holds white space.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The path, quoted when needed.</returns>
    internal static string Quote(string path) => LocalFiles.CommandLinePath(path);

    /// <summary>Adds the arguments, options and action to a new command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private Command Build(CliServices services)
    {
        Command command = new("import", Description);
        command.Arguments.Add(_file);
        command.Options.Add(_format);
        command.Options.Add(_from);
        command.Options.Add(_activateArchived);
        command.Options.Add(_domain);
        command.Options.Add(_template);
        command.Options.Add(_tag);
        command.Options.Add(_batchSize);
        command.Options.Add(_dryRun);
        command.Options.Add(_report);
        command.Options.Add(_force);
        command.Options.Add(_resume);
        command.Options.Add(_retryUnknown);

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
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, ParseResult parse, CancellationToken cancellationToken)
    {
        string path = parse.GetValue(_file) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new CliException("Name the file to import, or - for standard input.", ExitCodes.Usage);
        }

        string? reportOption = parse.GetValue(_report);
        string? resume = parse.GetValue(_resume);
        bool force = parse.GetValue(_force);
        bool dryRun = parse.GetValue(_dryRun);
        bool retryUnknown = parse.GetValue(_retryUnknown);
        bool activateArchived = parse.GetValue(_activateArchived);
        string? from = parse.GetValue(_from);
        int batchSize = parse.GetValue(_batchSize) ?? DefaultBatchSize;

        if (batchSize is < 1 or > MaxBatchSize)
        {
            throw new CliException("--batch-size must be between 1 and 10000.", ExitCodes.Usage);
        }

        if (from is not null && !string.Equals(from.Trim(), Firebase, StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException("--from must be firebase.", ExitCodes.Usage);
        }

        if (activateArchived && from is null)
        {
            throw new CliException("--activate-archived needs --from firebase.", ExitCodes.Usage);
        }

        if (retryUnknown && resume is null)
        {
            throw new CliException("--retry-unknown needs --resume.", ExitCodes.Usage);
        }

        if (reportOption is not null && string.IsNullOrWhiteSpace(reportOption))
        {
            throw new CliException("Name the report file with --report <path>.", ExitCodes.Usage);
        }

        if (resume is not null && string.IsNullOrWhiteSpace(resume))
        {
            throw new CliException("Name the report file with --resume <path>, or - for standard input.", ExitCodes.Usage);
        }

        if (string.Equals(reportOption, LocalFiles.StandardStream, StringComparison.Ordinal))
        {
            // Everywhere else - is a standard stream; the report would land in the result on standard output.
            throw new CliException(
                "--report needs a file name; the import result already goes to standard output.",
                ExitCodes.Usage,
                "Add --output json for a machine-readable result.");
        }

        if (string.Equals(path, LocalFiles.StandardStream, StringComparison.Ordinal)
            && string.Equals(resume, LocalFiles.StandardStream, StringComparison.Ordinal))
        {
            throw new CliException(
                "Standard input can hold either the rows or the report of --resume, not both.",
                ExitCodes.Usage,
                "Name the report with --resume <file>.");
        }

        if (reportOption is not null && resume is not null && ImportReport.SamePath(reportOption, resume))
        {
            throw new CliException("--report must name another file than --resume.", ExitCodes.Usage);
        }

        if (reportOption is not null && !force && File.Exists(reportOption))
        {
            throw new CliException(reportOption + " already exists. Add --force to replace it.", ExitCodes.Usage);
        }

        string format = ResolveFormat(parse.GetValue(_format), path, isExport: from is not null);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        string text = await LocalFiles.ReadTextAsync(path, context.OpenStandardInput, MaxInputBytes, cancellationToken);
        FirebaseExport? firebase = from is null ? null : FirebaseExportReader.Read(text);
        (List<ImportRow> rows, List<string> ignored) = firebase is null
            ? ImportReader.Read(text, format, context.LocalTimeZone)
            : (firebase.Rows.Select(source => source.Row).ToList(), []);
        if (ignored.Count > 0)
        {
            context.Output.Info("Ignored columns: " + string.Join(", ", ignored) + ".");
        }

        if (rows.Count == 0)
        {
            string subject = string.Equals(path, LocalFiles.StandardStream, StringComparison.Ordinal) ? "Standard input" : path;
            throw new CliException(subject + " holds no rows to import.", ExitCodes.Usage);
        }

        if (resume is not null)
        {
            await ApplyResumeAsync(context, rows, resume, acceptUnknown: retryUnknown || firebase is not null, cancellationToken);
        }

        DomainResolver domains = new(api);
        TemplateResolver templates = new(api);
        if (firebase is not null)
        {
            await FirebaseImport.CompleteAsync(
                context,
                firebase,
                domains,
                new AppResolver(api),
                parse.GetValue(_domain),
                activateArchived,
                dryRun,
                hasReport: reportOption is not null,
                cancellationToken);
        }

        await PrepareAsync(rows, parse, domains, templates, cancellationToken);
        if (firebase is not null)
        {
            await FirebaseImport.SkipExistingAsync(context, api, firebase, cancellationToken);
        }

        if (dryRun)
        {
            await CheckAsync(rows, templates, cancellationToken);
            bool written = await WriteReportAsync(context, rows, reportOption, force);
            WriteOutput(context, rows, dryRun: true, resumeFindsLinks: firebase is not null, written ? reportOption : null);
            return rows.Any(row => row.Status == ImportRowResult.Invalid) ? ExitCodes.InvalidData : ExitCodes.Success;
        }

        List<ImportRow> pending = rows.Where(row => row.IsPending).ToList();
        CliException? stop = await new BulkImporter(context, api, batchSize).SendAsync(pending, cancellationToken);
        string? stopPosition = stop is null ? null : StopPosition(pending);

        if (stop is not null && stop.ExitCode != ExitCodes.Cancelled)
        {
            try
            {
                await UnknownRowSettler.SettleAsync(api, rows, context.Now, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Ctrl+C while settling: the rows not looked at stay unknown, which they are.
            }
        }

        // The report this run wrote, or null: the hint below may only name a file this run wrote.
        bool anyUnknown = rows.Any(row => row.Status == ImportRowResult.Unknown);
        string? reportPath;
        if (reportOption is not null)
        {
            reportPath = await WriteReportAsync(context, rows, reportOption, force) ? reportOption : null;
        }
        else
        {
            reportPath = stop is not null || anyUnknown ? await WriteDefaultReportAsync(context, rows) : null;
        }

        try
        {
            WriteOutput(context, rows, dryRun: false, resumeFindsLinks: firebase is not null, reportPath);
        }
        catch (CliException) when (stop is not null)
        {
            // Standard output cannot be written. The message below is more important: it says how to continue the import.
        }

        if (stop is not null)
        {
            int notSent = rows.Count(row => row.Status == ImportRowResult.NotSent);
            int unknown = rows.Count(row => row.Status == ImportRowResult.Unknown);
            string hint = Rows(notSent, "was not sent", "were not sent")
                + " and " + (unknown == 1 ? "1 has" : unknown.ToString(CultureInfo.InvariantCulture) + " have")
                + " an unknown result; "
                + (reportPath is null
                    ? "no report could be written, so check which links were created before you import the file again."
                    : reportPath + " lists every row. Continue with `" + ResumeCommand(parse, path, format, reportPath) + "`.");
            throw new CliException(
                "The import stopped " + stopPosition + ": " + stop.Message,
                stop.ExitCode,
                hint,
                stop.InnerException ?? stop);
        }

        bool anyRefused = rows.Any(row => row.Status is ImportRowResult.Failed or ImportRowResult.Invalid);
        return anyRefused ? ExitCodes.InvalidData : ExitCodes.Success;
    }

    /// <summary>The format of the input: <c>--format</c>, else CSV for an export, else the file name's extension.</summary>
    /// <param name="format">The value of <c>--format</c>, or <see langword="null"/>.</param>
    /// <param name="path">The file as typed, or <c>-</c>.</param>
    /// <param name="isExport">Whether <c>--from</c> says that another service wrote the file.</param>
    /// <returns><see cref="ImportReader.Ndjson"/> or <see cref="ImportReader.Csv"/>.</returns>
    /// <exception cref="CliException">
    /// The format is not known, cannot be told or is not the one of the export (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    private static string ResolveFormat(string? format, string path, bool isExport)
    {
        if (format is not null)
        {
            string chosen = format.Trim().ToLowerInvariant();
            if (isExport && chosen == ImportReader.Ndjson)
            {
                throw new CliException("--from firebase reads a CSV file; leave out --format.", ExitCodes.Usage);
            }

            return chosen is ImportReader.Ndjson or ImportReader.Csv
                ? chosen
                : throw new CliException("--format must be ndjson or csv.", ExitCodes.Usage);
        }

        if (isExport)
        {
            return ImportReader.Csv;
        }

        string? fromName = string.Equals(path, LocalFiles.StandardStream, StringComparison.Ordinal) ? null : ImportReader.FormatOf(path);
        return fromName ?? throw new CliException("Name the format with --format ndjson or --format csv.", ExitCodes.Usage);
    }

    /// <summary>
    /// Applies the report of an earlier run: a row it created is skipped with that run's id, short URL and
    /// detail; a row whose result was unknown is refused unless such rows are accepted.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="resume">The report as typed.</param>
    /// <param name="acceptUnknown">
    /// Whether rows with an unknown result go on: after <c>--retry-unknown</c>, and in an export, whose links are
    /// looked up (<see cref="FirebaseImport.SkipExistingAsync"/>).
    /// </param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>A task that completes when the rows are marked.</returns>
    /// <exception cref="CliException">The report cannot be read, or rows have an unknown result (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static async Task ApplyResumeAsync(
        CliContext context,
        List<ImportRow> rows,
        string resume,
        bool acceptUnknown,
        CancellationToken cancellationToken)
    {
        Dictionary<string, ImportRowResult> earlier = await ImportReport.ReadAsync(resume, context.OpenStandardInput, cancellationToken);

        List<string> unknown = rows
            .Where(row => earlier.TryGetValue(row.Ref, out ImportRowResult? result) && result.Status == ImportRowResult.Unknown)
            .Select(row => row.Ref)
            .ToList();
        if (unknown.Count > 0 && !acceptUnknown)
        {
            string listed = string.Join(", ", unknown.Take(MaxListedRefs));
            if (unknown.Count > MaxListedRefs)
            {
                listed += string.Create(CultureInfo.InvariantCulture, $" and {unknown.Count - MaxListedRefs} more");
            }

            throw new CliException(
                Rows(unknown.Count, "has an unknown result in ", "have an unknown result in ") + resume + ": " + listed + ". "
                    + (unknown.Count == 1
                        ? "Check it with `kyberware links get`, then add --retry-unknown to send it again."
                        : "Check them with `kyberware links get`, then add --retry-unknown to send them again."),
                ExitCodes.Usage);
        }

        foreach (ImportRow row in rows)
        {
            if (!earlier.TryGetValue(row.Ref, out ImportRowResult? result))
            {
                continue;
            }

            row.MayExist = result.Status == ImportRowResult.Unknown;
            if (result.Status is ImportRowResult.Created or ImportRowResult.Skipped)
            {
                row.MarkSkipped(result.Id, result.ShortUrl, result.Detail);
            }
        }
    }

    /// <summary>
    /// Completes the rows still to send: their domain (the row's, <c>--domain</c>, else the default
    /// domain), their template, the <c>--tag</c> values, an empty target URL where the API takes one,
    /// and the line that is sent.
    /// </summary>
    /// <param name="rows">The rows.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="domains">Finds domains, read once.</param>
    /// <param name="templates">Finds templates, read once.</param>
    /// <param name="cancellationToken">Cancels the lookups.</param>
    /// <returns>A task that completes when every row is ready or marked invalid.</returns>
    /// <exception cref="CliException"><c>--domain</c> or <c>--template</c> names nothing, or there is no default domain.</exception>
    private async Task PrepareAsync(
        List<ImportRow> rows,
        ParseResult parse,
        DomainResolver domains,
        TemplateResolver templates,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> extraTags = LinkOptionParsers.SplitList(parse.GetValue(_tag));
        string? domainOption = parse.GetValue(_domain);
        string? templateOption = parse.GetValue(_template);

        Guid? defaultDomain = domainOption is null ? null : await domains.ResolveIdAsync(domainOption, cancellationToken);
        Guid? defaultTemplate = templateOption is null ? null : (await templates.ResolveAsync(templateOption, cancellationToken)).Id;

        Dictionary<string, (Guid? Id, string? Problem)> domainIds = new(StringComparer.Ordinal);
        Dictionary<string, (Guid? Id, string? Problem)> templateIds = new(StringComparer.Ordinal);

        foreach (ImportRow row in rows)
        {
            if (!row.IsPending || row.Link is not { } link)
            {
                continue;
            }

            if (!HasValue(link, "domain_id"))
            {
                Guid domainId;
                if (row.DomainReference is { } domainReference)
                {
                    (Guid? id, string? problem) = await LookUpAsync(
                        domainIds,
                        domainReference,
                        reference => domains.ResolveIdAsync(reference, cancellationToken));
                    if (id is not Guid found)
                    {
                        row.MarkInvalid(problem ?? domainReference + " is not a domain of this workspace.");
                        continue;
                    }

                    domainId = found;
                }
                else
                {
                    defaultDomain ??= (await domains.DefaultAsync(cancellationToken)).Id;
                    domainId = defaultDomain.Value;
                }

                link["domain_id"] = domainId.ToString("D", CultureInfo.InvariantCulture);
            }

            if (!HasValue(link, "campaign_id"))
            {
                if (row.TemplateReference is { } templateReference)
                {
                    (Guid? id, string? problem) = await LookUpAsync(
                        templateIds,
                        templateReference,
                        async reference => (await templates.ResolveAsync(reference, cancellationToken)).Id);
                    if (id is not Guid found)
                    {
                        row.MarkInvalid(problem ?? "There is no template named \"" + templateReference + "\".");
                        continue;
                    }

                    link["campaign_id"] = found.ToString("D", CultureInfo.InvariantCulture);
                }
                else if (defaultTemplate is Guid template)
                {
                    link["campaign_id"] = template.ToString("D", CultureInfo.InvariantCulture);
                }
            }

            if (extraTags.Count > 0)
            {
                AddTags(link, extraTags);
            }

            if (!HasText(link, "target_url"))
            {
                if (!HasValue(link, "campaign_id") && link["routing_rules"] is not JsonArray { Count: > 0 })
                {
                    row.MarkInvalid("The row has no target_url.");
                    continue;
                }

                link["target_url"] = string.Empty;
            }

            JsonObject item = new()
            {
                ["ref"] = row.Ref,
                ["link"] = link,
            };
            string line = item.ToJsonString(LineOptions);

            // The link stays the row's own, outside the item, for the checks of a dry run.
            _ = item.Remove("link");
            if (line.Length > MaxLineLength)
            {
                row.MarkInvalid("The row is longer than the server accepts (256 KiB).");
                continue;
            }

            row.Line = line;
        }
    }

    /// <summary>Looks a domain or template up once per distinct reference; a reference that names nothing makes its rows invalid.</summary>
    /// <param name="cache">The answers so far.</param>
    /// <param name="reference">The reference as written in the row.</param>
    /// <param name="resolve">Resolves a reference to an id.</param>
    /// <returns>The id, or the problem that makes the row invalid.</returns>
    private static async Task<(Guid? Id, string? Problem)> LookUpAsync(
        Dictionary<string, (Guid? Id, string? Problem)> cache,
        string reference,
        Func<string, Task<Guid>> resolve)
    {
        if (cache.TryGetValue(reference, out (Guid? Id, string? Problem) known))
        {
            return known;
        }

        (Guid? Id, string? Problem) answer;
        try
        {
            answer = (await resolve(reference), null);
        }
        catch (CliException ex) when (ex.ExitCode is ExitCodes.NotFound or ExitCodes.Usage)
        {
            answer = (null, ex.Message);
        }

        cache[reference] = answer;
        return answer;
    }

    /// <summary>The checks of a dry run, as far as they can be made without creating anything.</summary>
    /// <param name="rows">The rows.</param>
    /// <param name="templates">Finds the templates whose values the server fills in.</param>
    /// <param name="cancellationToken">Cancels the template lookups.</param>
    /// <returns>A task that completes when every row is valid or invalid.</returns>
    private static async Task CheckAsync(List<ImportRow> rows, TemplateResolver templates, CancellationToken cancellationToken)
    {
        Dictionary<Guid, (CampaignResponse? Template, string? Problem)> templateCache = new();
        foreach (ImportRow row in rows)
        {
            if (!row.IsPending || row.Link is not { } link)
            {
                continue;
            }

            if (!StrictLinkReader.TryRead(link, out CreateLinkRequest? request, out string? unreadable))
            {
                row.MarkInvalid(unreadable);
                continue;
            }

            CampaignResponse? template = null;
            if (request.CampaignId is Guid campaignId)
            {
                if (!templateCache.TryGetValue(campaignId, out (CampaignResponse? Template, string? Problem) found))
                {
                    found = await ReadTemplateAsync(templates, campaignId, cancellationToken);
                    templateCache[campaignId] = found;
                }

                if (found.Problem is { } missing)
                {
                    row.MarkInvalid(missing);
                    continue;
                }

                template = found.Template;
            }

            string? problem = CheckRequest(request, template);
            if (problem is null)
            {
                row.Status = ImportRowResult.Valid;
            }
            else
            {
                row.MarkInvalid(problem);
            }
        }
    }

    /// <summary>
    /// Reads a template, whose tags the server adds to the link's own and whose target, deep link path,
    /// Open Graph metadata and rules it uses where the link has none.
    /// </summary>
    /// <param name="templates">Finds templates.</param>
    /// <param name="id">The template id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The template, or the problem when there is no such template.</returns>
    private static async Task<(CampaignResponse? Template, string? Problem)> ReadTemplateAsync(
        TemplateResolver templates,
        Guid id,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await templates.ResolveAsync(id.ToString("D", CultureInfo.InvariantCulture), cancellationToken), null);
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.NotFound)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// Checks one link as the server would before creating it, as far as that needs neither the database nor
    /// the network: the URLs go through the server's offline syntax check
    /// (<see cref="TargetUrlPolicy.ValidateSyntax(string?)"/>), not its address and reputation lookups. Where
    /// the link has no deep link path, Open Graph metadata, target or rules of its own, the template's are
    /// checked, as the server uses them, and the problem names the template.
    /// </summary>
    /// <param name="request">The link.</param>
    /// <param name="template">Its template, or <see langword="null"/>.</param>
    /// <returns>The first problem, or <see langword="null"/> when the row is valid.</returns>
    private static string? CheckRequest(CreateLinkRequest request, CampaignResponse? template)
    {
        if (!string.IsNullOrWhiteSpace(request.Slug))
        {
            if (!SlugPolicy.TryNormalize(request.Slug, out string slug))
            {
                return "The slug contains characters that are not allowed. Use letters, digits, hyphens, and underscores.";
            }

            if (SlugPolicy.IsReserved(slug))
            {
                return "That slug is reserved by the engine and cannot be used for a link.";
            }

            if (!SlugPolicy.IsValidCustom(slug))
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"A custom slug must be {SlugPolicy.MinCustomLength} to {SlugPolicy.MaxLength} characters.");
            }
        }

        // The server counts the link's tags and the template's together, before it removes duplicates.
        // The reader drops null members; the guards keep a null list from failing the dry run anyway.
        IReadOnlyList<string> templateTags = template?.Tags ?? [];
        IReadOnlyList<string> tags = [.. request.Tags ?? [], .. templateTags];
        if (tags.Count > MaxTags)
        {
            string withTemplate = templateTags.Count > 0 ? " with its template" : string.Empty;
            return string.Create(CultureInfo.InvariantCulture, $"A link may carry at most {MaxTags} tags; this row has {tags.Count}{withTemplate}.");
        }

        if (tags.Any(tag => string.IsNullOrWhiteSpace(tag) || tag.Trim().Length > MaxTagLength))
        {
            return string.Create(CultureInfo.InvariantCulture, $"A tag must be between 1 and {MaxTagLength} characters.");
        }

        if (request.Utm.FirstOrDefault(parameter => parameter.Value is null).Key is { } withoutValue)
        {
            return "The UTM parameter \"" + withoutValue + "\" has no value. Leave it out.";
        }

        if (request.StartsAt is DateTimeOffset startsAt && request.ExpiresAt is DateTimeOffset expiresAt && expiresAt <= startsAt)
        {
            return "The expiry must be later than the activation instant.";
        }

        string? ownDeeplinkPath = TrimToNull(request.DeeplinkPath);
        string? deeplinkProblem = RoutingRuleValidator.ValidateDeeplinkPath(ownDeeplinkPath ?? TrimToNull(template?.DeeplinkPath));
        if (deeplinkProblem is not null)
        {
            return ownDeeplinkPath is null ? FromTemplate(deeplinkProblem) : deeplinkProblem;
        }

        // A row's own Open Graph object replaces the template's whole; the server checks the image untrimmed.
        string? image = (request.Og ?? template?.Og)?.ImageUrl;
        if (!string.IsNullOrWhiteSpace(image) && Refusal("The Open Graph image URL", image) is { } imageProblem)
        {
            return request.Og is null ? FromTemplate(imageProblem) : imageProblem;
        }

        bool ownTarget = !string.IsNullOrWhiteSpace(request.TargetUrl);
        string target = ownTarget ? request.TargetUrl.Trim() : template?.TargetUrl?.Trim() ?? string.Empty;
        if (target.Length > 0 && Refusal("The target", target) is { } targetProblem)
        {
            return ownTarget ? targetProblem : FromTemplate(targetProblem);
        }

        bool ownRules = request.RoutingRules is { Count: > 0 };
        IReadOnlyList<RoutingRule>? rules = ownRules
            ? request.RoutingRules
            : template?.RoutingRules is { Count: > 0 } templateRules ? templateRules : null;
        if (rules is null)
        {
            // The server makes one web rule of the target, which needs a target to point at.
            if (target.Length == 0)
            {
                return template is null
                    ? "The row has no target_url."
                    : "The row has no target_url, and its template has neither a target URL nor routing rules.";
            }
        }
        else
        {
            // The template's rules get the server's checks only: their lint is the template's business.
            string[] problems = RulesValidator.Validate(rules, lint: ownRules ? null : _ => false, map: null, allowEmpty: true)
                .Where(problem => problem.IsBlocking)
                .Select(problem => RuleProblemFormatter.Format(problem, rules))
                .ToArray();
            if (problems.Length > 0)
            {
                string rulesProblem = "The routing rules are not valid: " + string.Join("; ", problems);
                return ownRules ? rulesProblem : FromTemplate(rulesProblem);
            }
        }

        return CheckOtherTargets(target, request.ExpiredUrl, rules ?? [], ownRules);
    }

    /// <summary>
    /// The rest of the server's check of every target: a link needs one URL somewhere, and the expired URL and
    /// the URLs of the rules go through the same syntax check as the target.
    /// </summary>
    /// <param name="target">The target, already checked; empty when the link has none.</param>
    /// <param name="expiredUrl">The expired URL.</param>
    /// <param name="rules">The rules that would be stored, already valid; empty when the server makes them of the target.</param>
    /// <param name="ownRules">Whether the rules are the row's own rather than its template's.</param>
    /// <returns>The first problem, or <see langword="null"/>.</returns>
    private static string? CheckOtherTargets(string target, string? expiredUrl, IReadOnlyList<RoutingRule> rules, bool ownRules)
    {
        List<(string Url, string Field)> candidates = TargetCandidates(target, expiredUrl, rules);
        if (candidates.Count == 0)
        {
            return "A link needs a target.";
        }

        foreach ((string url, string field) in candidates)
        {
            if (field == TargetField)
            {
                continue;
            }

            UrlSafetyVerdict verdict = TargetUrlPolicy.ValidateSyntax(url);
            if (verdict.Level == UrlSafetyLevel.Safe)
            {
                continue;
            }

            if (field == ExpiredUrlField)
            {
                return Refusal("The expired URL", url);
            }

            string problem = "The routing rules are not valid: " + RuleProblemFormatter.Format(
                new RuleProblem(field, verdict.Reason ?? string.Empty, null, null, RuleProblemSource.Validator),
                rules);
            return ownRules ? problem : FromTemplate(problem);
        }

        return null;
    }

    /// <summary>
    /// The URLs the server puts through its target check, in its order: the target, the expired URL, then
    /// <c>then.url</c> and <c>then.store_url</c> of every rule, whatever its action. Each is trimmed, blank ones
    /// are left out, and so is one that differs from an earlier one only in case.
    /// </summary>
    /// <param name="target">The target.</param>
    /// <param name="expiredUrl">The expired URL.</param>
    /// <param name="rules">The rules.</param>
    /// <returns>Each URL with its field: <c>target_url</c>, <c>expired_url</c> or a rule path such as <c>rules[0].then.url</c>.</returns>
    internal static List<(string Url, string Field)> TargetCandidates(string? target, string? expiredUrl, IReadOnlyList<RoutingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<(string Url, string Field)> candidates = [];
        Add(target, TargetField);
        Add(expiredUrl, ExpiredUrlField);
        for (int i = 0; i < rules.Count; i++)
        {
            if (rules[i]?.Then is { } then)
            {
                string rule = string.Create(CultureInfo.InvariantCulture, $"rules[{i}].then.");
                Add(then.Url, rule + "url");
                Add(then.StoreUrl, rule + "store_url");
            }
        }

        return candidates;

        void Add(string? url, string field)
        {
            if (!string.IsNullOrWhiteSpace(url) && seen.Add(url.Trim()))
            {
                candidates.Add((url.Trim(), field));
            }
        }
    }

    /// <summary>Puts one URL through the server's syntax check and words a refusal as the server does.</summary>
    /// <param name="subject">What the URL is, for example <c>The target</c>.</param>
    /// <param name="url">The URL.</param>
    /// <returns><c>&lt;subject&gt; was refused by the &lt;source&gt; check: &lt;reason&gt;</c>, or <see langword="null"/> when the URL passes.</returns>
    private static string? Refusal(string subject, string url)
    {
        UrlSafetyVerdict verdict = TargetUrlPolicy.ValidateSyntax(url);
        return verdict.Level == UrlSafetyLevel.Safe
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{subject} was refused by the {verdict.Source} check: {verdict.Reason}");
    }

    /// <summary>Words a problem with a value the row took from its template: "The target …" becomes "The template's target …".</summary>
    /// <param name="problem">The problem as it reads for the row's own value.</param>
    /// <returns>The problem naming the template.</returns>
    private static string FromTemplate(string problem) =>
        problem.StartsWith("The ", StringComparison.Ordinal) ? "The template's " + problem["The ".Length..] : problem;

    /// <summary>Trims a value as the server does: blank becomes <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value, or <see langword="null"/>.</returns>
    private static string? TrimToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Appends the <c>--tag</c> values to a link's tags.</summary>
    /// <param name="link">The link.</param>
    /// <param name="tags">The tags to add.</param>
    /// <remarks>A <c>tags</c> member that is not a list is left as it is: the server refuses the row and says why.</remarks>
    private static void AddTags(JsonObject link, IReadOnlyList<string> tags)
    {
        if (!link.TryGetPropertyValue("tags", out JsonNode? node) || node is null)
        {
            node = new JsonArray();
            link["tags"] = node;
        }

        if (node is JsonArray list)
        {
            foreach (string tag in tags)
            {
                list.Add((JsonNode?)JsonValue.Create(tag));
            }
        }
    }

    /// <summary>Whether a link has a member with a value other than <c>null</c>.</summary>
    /// <param name="link">The link.</param>
    /// <param name="name">The wire name.</param>
    /// <returns><see langword="true"/> when the member is present and not <c>null</c>.</returns>
    private static bool HasValue(JsonObject link, string name) =>
        link.TryGetPropertyValue(name, out JsonNode? node) && node is not null;

    /// <summary>Whether a link has a string member that is not blank.</summary>
    /// <param name="link">The link.</param>
    /// <param name="name">The wire name.</param>
    /// <returns><see langword="true"/> for a string that is not blank.</returns>
    private static bool HasText(JsonObject link, string name) =>
        link.TryGetPropertyValue(name, out JsonNode? node)
        && node is JsonValue value
        && value.TryGetValue(out string? text)
        && !string.IsNullOrWhiteSpace(text);

    /// <summary>Where the import stopped: after the last row that has a result, else before the first row sent.</summary>
    /// <param name="sent">The rows that were to be sent, in order.</param>
    /// <returns>For example <c>after row 12</c> or <c>before row 2</c>.</returns>
    private static string StopPosition(List<ImportRow> sent)
    {
        ImportRow? last = sent.LastOrDefault(row => row.Status is ImportRowResult.Created or ImportRowResult.Failed);
        if (last is not null)
        {
            return "after row " + last.Number.ToString(CultureInfo.InvariantCulture);
        }

        return sent.Count > 0 ? "before row " + sent[0].Number.ToString(CultureInfo.InvariantCulture) : "before any row was sent";
    }

    /// <summary>Writes the report, when there is a path for it; a failure is a warning that keeps the exit code.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="path">The report path, or <see langword="null"/> for no report.</param>
    /// <param name="overwrite">Whether an existing file may be replaced (<c>--force</c> with <c>--report</c>).</param>
    /// <returns>Whether the report was written.</returns>
    /// <remarks>Written without the command's cancellation token: after Ctrl+C the report is what is left.</remarks>
    private static async Task<bool> WriteReportAsync(CliContext context, List<ImportRow> rows, string? path, bool overwrite)
    {
        if (path is null)
        {
            return false;
        }

        try
        {
            await ImportReport.WriteAsync(path, rows.Select(row => row.ToResult()), overwrite, CancellationToken.None);
            return true;
        }
        catch (CliException ex)
        {
            WarnReportNotWritten(context, path, ReasonOf(ex, path));
            return false;
        }
    }

    /// <summary>
    /// Writes the report of a run without <c>--report</c> to <see cref="ImportReport.DefaultPath(DateTimeOffset)"/>,
    /// or, when another import that stopped in the same second holds that name, to the next free numbered
    /// name; an existing file is never replaced. A failure is a warning that keeps the exit code.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="rows">The rows.</param>
    /// <returns>The report this run wrote, or <see langword="null"/> when none could be written.</returns>
    /// <remarks>Written without the command's cancellation token: after Ctrl+C the report is what is left.</remarks>
    private static async Task<string?> WriteDefaultReportAsync(CliContext context, List<ImportRow> rows)
    {
        List<ImportRowResult> results = rows.Select(row => row.ToResult()).ToList();
        for (int number = 1; ; number++)
        {
            string path = ImportReport.DefaultPath(context.Now, number);
            try
            {
                await ImportReport.WriteAsync(path, results, overwrite: false, CancellationToken.None);
                return path;
            }
            catch (CliException) when (number < ImportReport.MaxDefaultNames && File.Exists(path))
            {
                // Another import holds this name: try the next number.
            }
            catch (CliException ex)
            {
                // --force does not apply to the default report, so its advice is left out.
                WarnReportNotWritten(context, path, File.Exists(path) ? "the file already exists" : ReasonOf(ex, path));
                return null;
            }
        }
    }

    /// <summary>The reason a report write failed, without the path the message starts with.</summary>
    /// <param name="error">The failure of <see cref="ImportReport.WriteAsync"/>.</param>
    /// <param name="path">The report path.</param>
    /// <returns>The reason.</returns>
    private static string ReasonOf(CliException error, string path)
    {
        string prefix = "Cannot write " + path + ": ";
        return error.Message.StartsWith(prefix, StringComparison.Ordinal) ? error.Message[prefix.Length..] : error.Message;
    }

    /// <summary>Warns that the report could not be written: <c>Cannot write the report &lt;path&gt;: &lt;reason&gt;.</c></summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="path">The report path.</param>
    /// <param name="reason">Why it could not be written.</param>
    private static void WarnReportNotWritten(CliContext context, string path, string reason) =>
        context.Output.Warning("Cannot write the report " + path + ": " + reason.TrimEnd('.') + ".");

    /// <summary>
    /// The command that continues a stopped import: the same file and the options that shape the rows
    /// still to send (<c>--format</c>, <c>--from</c>, <c>--activate-archived</c>, <c>--domain</c>,
    /// <c>--template</c>, every <c>--tag</c> and <c>--batch-size</c>, each only when given), then
    /// <c>--resume &lt;report&gt;</c>. Without such options
    /// it is <c>kyberware links import &lt;file&gt; --resume &lt;report&gt;</c>.
    /// </summary>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="path">The file as typed, or <c>-</c>.</param>
    /// <param name="format">The format the file was read in.</param>
    /// <param name="report">The report this run wrote.</param>
    /// <returns>The command line.</returns>
    private string ResumeCommand(ParseResult parse, string path, string format, string report)
    {
        StringBuilder command = new("kyberware links import ");
        command.Append(Quote(path));
        if (parse.GetValue(_format) is not null)
        {
            command.Append(" --format ").Append(format);
        }

        if (parse.GetValue(_from) is not null)
        {
            command.Append(" --from ").Append(Firebase);
        }

        if (parse.GetValue(_activateArchived))
        {
            command.Append(" --activate-archived");
        }

        if (parse.GetValue(_domain) is { } domain && !string.IsNullOrWhiteSpace(domain))
        {
            command.Append(" --domain ").Append(Quote(domain.Trim()));
        }

        if (parse.GetValue(_template) is { } template && !string.IsNullOrWhiteSpace(template))
        {
            command.Append(" --template ").Append(Quote(template.Trim()));
        }

        foreach (string tag in LinkOptionParsers.SplitList(parse.GetValue(_tag)))
        {
            command.Append(" --tag ").Append(Quote(tag));
        }

        if (parse.GetValue(_batchSize) is int batchSize)
        {
            command.Append(" --batch-size ").Append(batchSize.ToString(CultureInfo.InvariantCulture));
        }

        return command.Append(" --resume ").Append(Quote(report)).ToString();
    }

    /// <summary>Writes the result of every row: the rows that need attention and a summary in a table, every row otherwise.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="dryRun">Whether this was a dry run.</param>
    /// <param name="resumeFindsLinks">Whether <c>--resume</c> looks for the links of rows with an unknown result itself.</param>
    /// <param name="reportPath">The report that was written, or <see langword="null"/>.</param>
    private static void WriteOutput(CliContext context, List<ImportRow> rows, bool dryRun, bool resumeFindsLinks, string? reportPath)
    {
        List<ImportRowResult> results = rows.Select(row => row.ToResult()).ToList();
        if (context.IsMachineFormat)
        {
            context.Output.WriteList(results, CsvColumns);
            if (reportPath is not null)
            {
                context.Output.Info("Report written to " + reportPath + ".");
            }

            return;
        }

        List<ImportRowResult> attention = results
            .Where(result => result.Status is not (ImportRowResult.Created or ImportRowResult.Skipped or ImportRowResult.Valid))
            .ToList();
        if (attention.Count > 0)
        {
            context.Output.WriteList(attention, TableColumns);
        }

        int CountOf(string status) => results.Count(result => string.Equals(result.Status, status, StringComparison.Ordinal));

        int created = CountOf(ImportRowResult.Created);
        int skipped = CountOf(ImportRowResult.Skipped);
        int failed = CountOf(ImportRowResult.Failed);
        int invalid = CountOf(ImportRowResult.Invalid);
        int unknown = CountOf(ImportRowResult.Unknown);
        int notSent = CountOf(ImportRowResult.NotSent);
        int valid = CountOf(ImportRowResult.Valid);

        if (dryRun)
        {
            if (invalid == 0)
            {
                context.Output.Success(valid == 1 ? "The row is valid." : string.Create(CultureInfo.InvariantCulture, $"All {valid} rows are valid."));
            }
            else
            {
                context.Output.Warning(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{invalid} of {valid + invalid} rows {(invalid == 1 ? "is" : "are")} not valid."));
            }
        }
        else if (created > 0)
        {
            context.Output.Success(created == 1
                ? "1 link created."
                : string.Create(CultureInfo.InvariantCulture, $"{created} links created."));
        }

        if (skipped > 0)
        {
            context.Output.Info(Rows(skipped, "was created by the earlier import and skipped.", "were created by the earlier import and skipped."));
        }

        if (failed > 0)
        {
            context.Output.Warning(Rows(failed, "failed.", "failed."));
        }

        if (invalid > 0 && !dryRun)
        {
            context.Output.Warning(Rows(invalid, "is not valid and was not sent.", "are not valid and were not sent."));
        }

        if (unknown > 0)
        {
            context.Output.Warning(
                Rows(unknown, "has an unknown result: it may have been created.", "have an unknown result: they may have been created.")
                    + (resumeFindsLinks ? string.Empty
                        : unknown == 1 ? " Check it before you import it again."
                        : " Check them before you import them again."));
        }

        if (notSent > 0)
        {
            context.Output.Info(Rows(notSent, "was not sent.", "were not sent."));
        }

        if (reportPath is not null)
        {
            context.Output.Info("Report written to " + reportPath + ".");
        }
    }
}
