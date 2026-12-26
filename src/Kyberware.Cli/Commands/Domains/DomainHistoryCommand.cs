using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// <c>kyberware domains history &lt;domain&gt;</c>: the recent checks of a domain, newest first
/// (<c>GET /api/v1/domains/{id}/verifications</c>), one table row per check run.
/// </summary>
/// <remarks>
/// The server records one row per check kind and run, so the newest <see cref="DefaultLimit"/> rows are about 50 runs.
/// In every format, a kind whose newest result failed or warned gets a warning saying since when. JSON and YAML print
/// the rows as the server returned them, CSV one row per record.
/// </remarks>
internal sealed class DomainHistoryCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Show the recent checks of a domain, newest first.";

    /// <summary>How many results are read without <c>--limit</c>.</summary>
    public const int DefaultLimit = 200;

    /// <summary>The largest <c>--limit</c>.</summary>
    public const int MaxLimit = 5_000;

    /// <summary>The information line after results that the limit cut.</summary>
    public const string OlderResults = "There are older results.";

    /// <summary>What <see cref="OlderResults"/> adds while a larger limit can show them.</summary>
    public const string LargerLimit = " Show more with --limit, at most 5000.";

    /// <summary>The CSV columns: <c>checked_at,kind,status,http_status,redirect_count</c>, one row per record.</summary>
    private static readonly IReadOnlyList<Column<DomainVerificationRecord>> CsvColumns =
    [
        new("checked_at", record => DisplayFormat.Iso(record.CheckedAt)),
        new("kind", record => record.Kind),
        new("status", record => record.Status),
        new("http_status", record => record.HttpStatus?.ToString(CultureInfo.InvariantCulture)),
        new("redirect_count", record => record.RedirectCount.ToString(CultureInfo.InvariantCulture)),
    ];

    /// <summary>The <c>&lt;domain&gt;</c> argument.</summary>
    private readonly Argument<string?> _domain = DomainArgument.Create();

    /// <summary><c>--limit &lt;n&gt;</c>.</summary>
    private readonly Option<int?> _limit = new("--limit")
    {
        Description = "How many results to read, from 1 to 5000. Default: 200.",
        HelpName = "n",
    };

    /// <summary>Builds <c>kyberware domains history</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        DomainHistoryCommand history = new();
        Command command = new("history", Description);
        command.Arguments.Add(history._domain);
        command.Options.Add(history._limit);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => history.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// The table columns, one row per run: <c>Checked</c> (local time), <c>DNS</c>, <c>HTTPS</c>,
    /// <c>Apple file</c> and <c>Android file</c> (<see cref="VerificationRun.Cell"/>).
    /// </summary>
    /// <param name="zone">The zone times are shown in.</param>
    /// <returns>The columns.</returns>
    internal static IReadOnlyList<Column<VerificationRun>> TableColumns(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("Checked", run => DisplayFormat.Timestamp(run.CheckedAt, zone)),
            new("DNS", run => run.Cell(DomainState.DnsKind)),
            new("HTTPS", run => run.Cell(DomainState.TlsKind)),
            new("Apple file", run => run.Cell(DomainState.AasaKind)),
            new("Android file", run => run.Cell(DomainState.AssetlinksKind)),
        ];
    }

    /// <summary>Shows the checks.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_domain) ?? string.Empty;
        int limit = context.Parse.GetValue(_limit) ?? DefaultLimit;
        if (limit is < 1 or > MaxLimit)
        {
            throw new CliException("--limit must be between 1 and 5000.", ExitCodes.Usage);
        }

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResponse domain = await new DomainResolver(api, AccessDenied.ReadDomains).ResolveAsync(reference, cancellationToken);
        string host = domain.Host;

        ApiList<DomainVerificationRecord> results;
        try
        {
            results = await api.GetListAsync<DomainVerificationRecord>(
                DomainApi.Verifications(domain.Id),
                null,
                cancellationToken,
                most: limit);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ReadDomains(ex);
        }

        List<DomainVerificationRecord> records = results.Items.OfType<DomainVerificationRecord>().ToList();
        List<VerificationRun> runs = VerificationRun.Group(records);
        if (context.Output.Format == OutputFormat.Table)
        {
            context.Output.WriteList(
                runs,
                TableColumns(context.LocalTimeZone),
                host + " has not been checked yet. Check it with `kyberware domains verify " + host + "`.");
        }
        else
        {
            context.Output.WriteList(records, CsvColumns);
        }

        if (results.HasMore)
        {
            context.Output.Info(limit < MaxLimit ? OlderResults + LargerLimit : OlderResults);
        }

        foreach (VerificationStreak streak in VerificationStreak.Find(runs))
        {
            context.Output.Warning(streak.Describe(context.LocalTimeZone));
        }

        return ExitCodes.Success;
    }
}
