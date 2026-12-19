using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// <c>kyberware webhooks list</c>: the webhooks of the workspace, newest first as the server lists them. Removed
/// webhooks only with <c>--all</c>; the command reads them all anyway, so it can say how many are hidden. Only
/// admin and owner keys with <c>keys:read</c> may list them.
/// </summary>
internal static class WebhookListCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "List the webhooks of the workspace, newest first.";

    /// <summary>What the table shows when the workspace has no webhook at all.</summary>
    public const string NoWebhooks =
        "There are no webhooks yet. Add one with `kyberware webhooks add <url> --event attribution.created`.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Option<bool> all = new("--all")
        {
            Description = "Include removed webhooks.",
            Arity = ArgumentArity.Zero,
        };

        Command list = new("list", Description);
        list.Options.Add(all);
        list.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            bool includeRemoved = parse.GetValue(all);
            return CommandRunner.RunAsync(context, token => RunAsync(context, includeRemoved, token), cancellationToken);
        });
        return list;
    }

    /// <summary>
    /// The line under the table: <c>&lt;n&gt; webhooks[ · &lt;k&gt; removed, shown with --all] · deliveries:
    /// kyberware webhooks deliveries list · for scripts: --json</c>.
    /// </summary>
    /// <param name="shown">The number of webhooks in the table.</param>
    /// <param name="hidden">The number of removed webhooks the table leaves out.</param>
    /// <param name="all">Whether <c>--all</c> was given.</param>
    /// <returns>The line.</returns>
    internal static string Footer(int shown, int hidden, bool all)
    {
        string count = shown == 1 ? "1 webhook" : DisplayFormat.Count(shown) + " webhooks";
        if (!all && hidden > 0)
        {
            count += " · " + DisplayFormat.Count(hidden) + " removed, shown with --all";
        }

        return count + " · deliveries: kyberware webhooks deliveries list · for scripts: --json";
    }

    /// <summary>Lists the webhooks.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="includeRemoved">Whether <c>--all</c> was given.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, bool includeRemoved, CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        IReadOnlyList<WebhookResponse> webhooks =
            await new WebhookLookup(api, AccessDenied.ReadWebhooks).ListAsync(cancellationToken);

        WebhookResponse[] shown = includeRemoved ? webhooks.ToArray() : webhooks.Where(webhook => webhook.IsActive).ToArray();
        int hidden = webhooks.Count - shown.Length;
        string empty = webhooks.Count == 0
            ? NoWebhooks
            : "There are no active webhooks. --all shows "
                + (hidden == 1 ? "the removed one." : "the " + DisplayFormat.Count(hidden) + " removed ones.");
        IReadOnlyList<Column<WebhookResponse>> columns = context.Output.Format == OutputFormat.Csv
            ? WebhookColumns.Csv()
            : WebhookColumns.Table(context.LocalTimeZone);
        context.Output.WriteList(shown, columns, empty);

        if (context.Output.Format == OutputFormat.Table && shown.Length > 0)
        {
            context.Output.Info(Footer(shown.Length, hidden, includeRemoved));
        }

        return ExitCodes.Success;
    }
}
