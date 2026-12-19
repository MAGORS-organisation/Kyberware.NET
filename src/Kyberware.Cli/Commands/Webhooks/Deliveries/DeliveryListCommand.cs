using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// <c>kyberware webhooks deliveries list</c>: the newest deliveries of the webhooks, newest first. The server has no
/// status filter and no cursor, so the command reads one page (at most 100) and filters it: without options it
/// shows the deliveries of the active webhooks, exactly the set <c>kyberware status</c> counts. Only admin and owner
/// keys with <c>keys:read</c> may list them.
/// </summary>
internal static class DeliveryListCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "List the recent deliveries, newest first.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Option<string?> webhook = WebhookArgument.CreateOption(
            "Show only the deliveries of this webhook: its id, the last 8 characters of its id, or its URL.");
        Option<string?> status = new("--status")
        {
            Description = "Show only the deliveries in this state: failed (given up or retrying), given-up, retrying, waiting or delivered.",
            HelpName = "status",
            Arity = ArgumentArity.ExactlyOne,
        };
        status.CompletionSources.Add(DeliveryStatusFilters.Names.ToArray());
        Option<int?> limit = new("--limit")
        {
            Description = "Read this many of the newest deliveries, from 1 to 100; the other options filter them. Default: 100.",
            HelpName = "n",
            Arity = ArgumentArity.ExactlyOne,
        };
        Option<bool> all = new("--all")
        {
            Description = "Include the deliveries of removed webhooks.",
            Arity = ArgumentArity.Zero,
        };
        Option<bool> payload = new("--payload")
        {
            Description = "Show the exact body of each delivery: in json, yaml and csv, and below the table.",
            Arity = ArgumentArity.Zero,
        };

        Command list = new("list", Description);
        list.Options.Add(webhook);
        list.Options.Add(status);
        list.Options.Add(limit);
        list.Options.Add(all);
        list.Options.Add(payload);
        list.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(
                context,
                token =>
                {
                    // The options are checked before the profile is read: a usage error needs no server.
                    Request request = Read(
                        parse.GetValue(webhook),
                        parse.GetValue(status),
                        parse.GetValue(limit),
                        parse.GetValue(all),
                        parse.GetValue(payload));
                    return RunAsync(context, request, token);
                },
                cancellationToken);
        });
        return list;
    }

    /// <summary>
    /// The line under the table: <c>&lt;count&gt; · &lt;next&gt; · for scripts: --json</c>, where the count is
    /// <c>&lt;n&gt; deliveries</c> when nothing was filtered out, else <c>&lt;n&gt; of the newest &lt;m&gt;
    /// deliveries</c>, and the next step is <c>replay-dead</c> when a shown delivery of an active webhook was given
    /// up, else <c>replay</c> of the first one that is retrying, else left out.
    /// </summary>
    /// <param name="shown">The deliveries in the table.</param>
    /// <param name="returned">The number of deliveries the server returned.</param>
    /// <param name="webhooks">The webhooks of the workspace by id.</param>
    /// <param name="named">The webhook <c>--webhook</c> named, or <see langword="null"/>.</param>
    /// <returns>The line.</returns>
    internal static string Footer(
        WebhookDeliveryResponse[] shown,
        int returned,
        Dictionary<Guid, WebhookResponse> webhooks,
        WebhookResponse? named)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(webhooks);

        string count = shown.Length == returned
            ? (shown.Length == 1 ? "1 delivery" : DisplayFormat.Count(shown.Length) + " deliveries")
            : DisplayFormat.Count(shown.Length) + " of the newest " + DisplayFormat.Count(returned) + " deliveries";

        string? next = null;
        if (shown.Any(delivery => DeliveryState.IsGivenUp(delivery) && IsOfActive(delivery, webhooks)))
        {
            next = "given up: kyberware webhooks deliveries replay-dead" + (named is null ? string.Empty : " --webhook " + ShortId.Of(named.Id));
        }
        else if (shown.FirstOrDefault(DeliveryState.IsRetrying) is { } retrying)
        {
            next = "send one now: kyberware webhooks deliveries replay " + ShortId.Of(retrying.Id);
        }

        return count + (next is null ? string.Empty : " · " + next) + " · for scripts: --json";
    }

    /// <summary>Reads the options without the server.</summary>
    /// <param name="webhook">The value of <c>--webhook</c>, or <see langword="null"/>.</param>
    /// <param name="status">The value of <c>--status</c>, or <see langword="null"/>.</param>
    /// <param name="limit">The value of <c>--limit</c>, or <see langword="null"/>.</param>
    /// <param name="all">Whether <c>--all</c> was given.</param>
    /// <param name="payload">Whether <c>--payload</c> was given.</param>
    /// <returns>The request.</returns>
    /// <exception cref="CliException">An option is not valid (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static Request Read(string? webhook, string? status, int? limit, bool all, bool payload)
    {
        if (limit is < 1 or > WebhookApi.MaxDeliveries)
        {
            throw new CliException("--limit must be between 1 and 100.", ExitCodes.Usage);
        }

        DeliveryStatusFilter? filter = status is null ? null : DeliveryStatusFilters.Parse(status);
        WebhookReference? reference = webhook is null ? null : WebhookReference.Parse(webhook);
        return new Request(
            reference,
            filter,
            status?.Trim().ToLowerInvariant(),
            limit ?? WebhookApi.MaxDeliveries,
            all,
            payload);
    }

    /// <summary>Lists the deliveries.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="request">The options.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, Request request, CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        WebhookLookup lookup = new(api, AccessDenied.ReadWebhooks);
        IReadOnlyList<WebhookResponse> listed = await lookup.ListAsync(cancellationToken);
        WebhookResponse? named = request.Webhook is null ? null : await lookup.ResolveAsync(request.Webhook, cancellationToken);
        Dictionary<Guid, WebhookResponse> webhooks = new();
        foreach (WebhookResponse webhook in listed)
        {
            webhooks.TryAdd(webhook.Id, webhook);
        }

        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            [WebhookApi.Limit] = request.Limit.ToString(CultureInfo.InvariantCulture),
            [WebhookApi.SubscriptionId] = named?.Id.ToString("D", CultureInfo.InvariantCulture),
            [WebhookApi.IncludePayload] = request.Payload ? "true" : null,
        };
        IReadOnlyList<WebhookDeliveryResponse> returned;
        try
        {
            returned = await api.GetAsync<IReadOnlyList<WebhookDeliveryResponse>>(
                WebhookApi.Deliveries,
                query,
                cancellationToken,
                retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ReadWebhooks(ex);
        }

        // Without --webhook and --all only the deliveries of the active webhooks count, as kyberware status counts them.
        WebhookDeliveryResponse[] ofActive = named is null && !request.All
            ? returned.Where(delivery => IsOfActive(delivery, webhooks)).ToArray()
            : returned.ToArray();
        WebhookDeliveryResponse[] shown = request.Filter is DeliveryStatusFilter filter
            ? ofActive.Where(delivery => DeliveryStatusFilters.Matches(filter, delivery)).ToArray()
            : ofActive;

        string returnedCount = DisplayFormat.Count(returned.Count);
        string empty = returned.Count == 0
            ? (named is null ? "There are no webhook deliveries yet." : "Webhook " + ShortId.Of(named.Id) + " has no deliveries yet.")
            : ofActive.Length == 0
                ? "The newest " + returnedCount + " deliveries all belong to removed webhooks. --all shows them."
                : "No delivery among the newest " + returnedCount + " has the status " + request.StatusText + ".";
        IReadOnlyList<Column<WebhookDeliveryResponse>> columns = context.Output.Format == OutputFormat.Csv
            ? DeliveryColumns.Csv(webhooks, request.Payload)
            : DeliveryColumns.Table(webhooks, context.LocalTimeZone);
        context.Output.WriteList(shown, columns, empty);

        if (context.Output.Format == OutputFormat.Table && shown.Length > 0)
        {
            if (request.Payload)
            {
                foreach (WebhookDeliveryResponse delivery in shown)
                {
                    if (delivery.Payload is { } body)
                    {
                        string heading = "Delivery " + ShortId.Of(delivery.Id) + " · " + TerminalText.Reveal(delivery.EventType ?? string.Empty)
                            + " · " + DisplayFormat.Timestamp(delivery.CreatedAt, context.LocalTimeZone);
                        context.Output.WriteCopyable(heading, [("Body", body)]);
                    }
                }
            }

            context.Output.Info(Footer(shown, returned.Count, webhooks, named));
        }

        if (returned.Count == request.Limit)
        {
            // The page is full, whatever the filters kept: older deliveries may exist.
            context.Output.Warning(request.Limit == WebhookApi.MaxDeliveries
                ? "Only the newest 100 deliveries were read: the server cannot page further, so older ones are not shown."
                : "Only the newest " + DisplayFormat.Count(request.Limit) + " deliveries were read, so older ones are not shown."
                    + " Add a larger --limit, at most 100, to read more.");
        }

        return ExitCodes.Success;
    }

    /// <summary>Whether a delivery belongs to an active webhook of the list.</summary>
    /// <param name="delivery">The delivery.</param>
    /// <param name="webhooks">The webhooks of the workspace by id.</param>
    /// <returns><see langword="true"/> when its webhook is listed and active.</returns>
    private static bool IsOfActive(WebhookDeliveryResponse delivery, Dictionary<Guid, WebhookResponse> webhooks) =>
        webhooks.TryGetValue(delivery.SubscriptionId, out WebhookResponse? webhook) && webhook.IsActive;

    /// <summary>The options of one invocation, read without the server.</summary>
    /// <param name="Webhook">The webhook <c>--webhook</c> names, or <see langword="null"/>.</param>
    /// <param name="Filter">The state <c>--status</c> names, or <see langword="null"/>.</param>
    /// <param name="StatusText">The <c>--status</c> value as typed, trimmed and lower case, or <see langword="null"/>.</param>
    /// <param name="Limit">The number of deliveries to read, 1 to 100.</param>
    /// <param name="All">Whether <c>--all</c> was given.</param>
    /// <param name="Payload">Whether <c>--payload</c> was given.</param>
    private sealed record Request(
        WebhookReference? Webhook,
        DeliveryStatusFilter? Filter,
        string? StatusText,
        int Limit,
        bool All,
        bool Payload);
}
