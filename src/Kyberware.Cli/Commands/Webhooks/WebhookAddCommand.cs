using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// <c>kyberware webhooks add &lt;url&gt; --event &lt;event&gt;</c>: adds a webhook (<c>POST /api/v1/webhooks</c>)
/// and shows its signing secret once, with how to check the signatures of its deliveries. Only owner keys with
/// <c>keys:read</c> and <c>keys:write</c> may add one.
/// </summary>
/// <remarks>
/// <para>
/// The server has no idempotency filter on this route, and a second create would make a second webhook with a
/// second secret, so the request is sent again only after a 429 (<see cref="WriteReplay.NotProcessedOnly"/>).
/// A request that ends without a readable answer, a gateway answer (502, 504) or Ctrl+C may still have created
/// the webhook, so the failure then says how to find and remove it.
/// </para>
/// <para>
/// Before the request the command reads the active webhooks, tolerating any failure, to name the old webhook on
/// the same address (add the new one, then remove the old one) and the count in the quota message.
/// </para>
/// </remarks>
internal sealed class WebhookAddCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Add a webhook for the events you choose. Its signing secret is shown once.";

    /// <summary>The command that lists the webhooks, in the hint of a webhook that may have been created.</summary>
    public const string ListCommand = "kyberware webhooks list";

    /// <summary>The command that removes a webhook, in the hint of a webhook that may have been created.</summary>
    public const string RemoveCommand = "kyberware webhooks remove <webhook>";

    /// <summary>The hint of a 400 whose field errors refuse the address.</summary>
    public const string UrlRefusedHint =
        "Use an HTTPS address whose host resolves only to public addresses; the server refuses private, loopback and internal hosts.";

    /// <summary>The help text of the <c>&lt;url&gt;</c> argument.</summary>
    public const string UrlDescription = "The HTTPS address that receives the events, for example https://hooks.example.com/kyberware.";

    /// <summary>The <c>--verbose</c> line when the active webhooks could not be read before the request.</summary>
    public const string PreReadSkipped = "Could not read the webhooks, so other webhooks on this address are not checked.";

    /// <summary>What was created, in the hint of a webhook that may have been created.</summary>
    private const string Thing = "webhook";

    /// <summary>The most other webhooks on the same address the command names.</summary>
    private const int MaxSameAddress = 3;

    /// <summary>The field of the server's field errors that refuses the address.</summary>
    private const string UrlField = "url";

    /// <summary>The <c>&lt;url&gt;</c> argument.</summary>
    private readonly Argument<string> _url = new("url")
    {
        Description = UrlDescription,
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary>The <c>--event</c> option: repeatable, each value may hold a comma list.</summary>
    private readonly Option<string[]> _event = new("--event")
    {
        Description = WebhookEventInput.OptionDescription,
        HelpName = "event",
        Arity = ArgumentArity.OneOrMore,
        AllowMultipleArgumentsPerToken = false,
    };

    /// <summary>Builds <c>kyberware webhooks add</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        WebhookAddCommand add = new();
        add._event.CompletionSources.Add(WebhookEvents.All.ToArray());

        Command command = new("add", Description);
        command.Arguments.Add(add._url);
        command.Options.Add(add._event);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => add.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Adds the webhook.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        // The input is checked before the profile is read: a usage error needs no server.
        Uri url = WebhookUrlInput.Parse(context.Parse.GetValue(_url));
        IReadOnlyList<string> events = WebhookEventInput.Parse(context.Parse.GetValue(_event));

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        IReadOnlyList<WebhookResponse>? active = await ReadActiveAsync(context, api, cancellationToken);
        CreateWebhookRequest request = new() { Url = url.OriginalString, EventTypes = events };
        WebhookCreatedResponse created = await SendAsync(api, request, active, cancellationToken);

        if (context.IsMachineFormat)
        {
            // The signing secret is standard Base64 and may start with +: CSV copies it exactly.
            context.Output.WriteDetails(created, WebhookColumns.CreatedRow(created), literal: ["secret"]);
        }

        Write(context, profile, created, url, events, active);
        return ExitCodes.Success;
    }

    /// <summary>
    /// Reads the active webhooks (<c>GET /api/v1/webhooks?onlyActive=true</c>). Any failure, a 403 included,
    /// skips them with a <c>--verbose</c> line; only Ctrl+C ends the command, before anything was sent.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The active webhooks, or <see langword="null"/> when they could not be read.</returns>
    private static async Task<IReadOnlyList<WebhookResponse>?> ReadActiveAsync(
        CliContext context,
        KyberwareApiClient api,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string?> query = new(StringComparer.Ordinal) { [WebhookApi.OnlyActive] = "true" };
        try
        {
            IReadOnlyList<WebhookResponse> listed = await api.GetAsync<IReadOnlyList<WebhookResponse>>(
                WebhookApi.Webhooks,
                query,
                cancellationToken,
                retryOnRateLimit: true);
            return [.. listed.Where(webhook => webhook.IsActive)];
        }
        catch (Exception ex) when (ex is KyberwareApiException or CliException)
        {
            if (context.Verbose)
            {
                context.WriteVerbose(PreReadSkipped);
            }

            return null;
        }
    }

    /// <summary>
    /// Sends <c>POST /api/v1/webhooks</c> with a fresh idempotency key, retried only after a 429, and turns the
    /// failures after which a webhook may exist without its secret into their messages.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="request">The body.</param>
    /// <param name="active">The active webhooks read before, or <see langword="null"/>, for the quota message.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The created webhook with its signing secret.</returns>
    /// <exception cref="CliException">
    /// The key may not add webhooks (<see cref="AccessDenied.ChangeWebhooks"/>, exit code 4); the workspace has as many
    /// active webhooks as the server allows (exit code 5); the server refused the address (exit code 5); or the
    /// request ended without an answer that shows nothing was created (<see cref="OneTimeSecret.MaybeCreated(Exception, string, string, string)"/>,
    /// exit code 1, or 130 when it was cancelled). A sign-in failure before the request was sent passes unchanged.
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other refusal.</exception>
    private static async Task<WebhookCreatedResponse> SendAsync(
        KyberwareApiClient api,
        CreateWebhookRequest request,
        IReadOnlyList<WebhookResponse>? active,
        CancellationToken cancellationToken)
    {
        try
        {
            return await api.SendAsync<CreateWebhookRequest, WebhookCreatedResponse>(
                HttpMethod.Post,
                WebhookApi.Webhooks,
                request,
                IdempotencyKeys.New(),
                cancellationToken,
                WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeWebhooks(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 409
            && string.Equals(ex.Problem?.Type, ProblemCodes.RateLimited, StringComparison.Ordinal))
        {
            throw QuotaReached(ex, active);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 400 && ex.Problem is { } problem && problem.Errors.ContainsKey(UrlField))
        {
            throw ProblemTranslator.WithHint(ex, UrlRefusedHint);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 502 or 504)
        {
            // A gateway answered instead of the server, which may have created the webhook meanwhile.
            throw OneTimeSecret.MaybeCreated(ex, Thing, ListCommand, RemoveCommand);
        }
        catch (CliException ex) when (!ex.IsRedirect && !ex.RequestNotSent)
        {
            // No readable answer: the webhook may exist without its secret having reached the CLI. A redirect never
            // reached the endpoint, and a sign-in that failed before the request was sent created nothing, so both
            // are reported as they are.
            throw OneTimeSecret.MaybeCreated(ex, Thing, ListCommand, RemoveCommand);
        }
        catch (OperationCanceledException ex)
        {
            throw OneTimeSecret.MaybeCreated(ex, Thing, ListCommand, RemoveCommand);
        }
    }

    /// <summary>
    /// The failure for the server's quota of active webhooks (409 <c>rate-limited</c>), worded without the
    /// server's detail, which speaks of tenants and subscriptions.
    /// </summary>
    /// <param name="exception">The refusal.</param>
    /// <param name="active">The active webhooks read before, or <see langword="null"/> when they are unknown.</param>
    /// <returns>The failure, exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    private static CliException QuotaReached(KyberwareApiException exception, IReadOnlyList<WebhookResponse>? active)
    {
        string message = active switch
        {
            null => "The workspace already has as many active webhooks as this server allows.",
            { Count: 1 } => "The workspace already has 1 active webhook, the most this server allows.",
            { Count: int count } => "The workspace already has " + DisplayFormat.Count(count) + " active webhooks, the most this server allows.",
        };
        return new CliException(
            message,
            ExitCodes.InvalidData,
            "Remove one you no longer need with `kyberware webhooks remove <webhook>`; `kyberware webhooks list` shows them.",
            exception);
    }

    /// <summary>
    /// Writes the result: the success line, the signing secret with its copy warning (table format only), the
    /// three signing lines, the warnings and notes about the choice, and how to send a test event. In the machine
    /// formats the lines go to standard error and the secret only into the document.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="profile">The profile, whose server publishes the signing keys.</param>
    /// <param name="created">The created webhook.</param>
    /// <param name="url">The address as sent.</param>
    /// <param name="events">The events as chosen, in their canonical spelling.</param>
    /// <param name="active">The active webhooks read before, or <see langword="null"/>.</param>
    private static void Write(
        CliContext context,
        ResolvedProfile profile,
        WebhookCreatedResponse created,
        Uri url,
        IReadOnlyList<string> events,
        IReadOnlyList<WebhookResponse>? active)
    {
        IOutputWriter output = context.Output;
        string shortId = ShortId.Of(created.Id);
        string createdUrl = created.Url ?? url.OriginalString;
        string address = WebhookDisplay.ShortUrl(createdUrl);

        output.Success(
            "Webhook " + shortId + " added: " + WebhookText.EventSentence(WebhookColumns.Events(created.EventTypes))
                + " events go to " + address + ".");
        OneTimeSecret.Write(output, created.Secret ?? string.Empty, OneTimeSecret.SigningSecretLabel, OneTimeSecret.SigningSecretWarning);
        foreach (string line in WebhookSigningHelp.Lines(profile.Server, created.SigningKeyId))
        {
            output.Info(line);
        }

        if (string.IsNullOrWhiteSpace(created.SigningKeyId))
        {
            output.Warning(
                "The server named no signing key, so it may not be able to send deliveries; `kyberware webhooks test "
                    + shortId + "` shows whether it can.");
        }

        if (IsPlainHttp(createdUrl, url))
        {
            output.Warning("Deliveries to " + WebhookDisplay.Host(createdUrl) + " go over plain HTTP, so anyone on the way can read them.");
        }

        if (events.Contains(WebhookEventInput.TestEvent, StringComparer.Ordinal))
        {
            output.Info(
                "webhook.test events come only from `kyberware webhooks test`, which sends one to any webhook;"
                    + " subscribing to them changes nothing.");
        }

        IEnumerable<WebhookResponse> sameAddress = (active ?? Array.Empty<WebhookResponse>())
            .Where(other => other.Id != created.Id
                && (string.Equals(other.Url, createdUrl, StringComparison.Ordinal)
                    || WebhookLookup.SameAddress(other.Url ?? string.Empty, createdUrl)))
            .Take(MaxSameAddress);
        foreach (WebhookResponse other in sameAddress)
        {
            string otherId = ShortId.Of(other.Id);
            output.Info(
                "Webhook " + otherId + " also sends events to " + WebhookText.Address(other)
                    + ". Once the new one works, remove the old one with `kyberware webhooks remove " + otherId + "`.");
        }

        output.Info("Send a test event now with `kyberware webhooks test " + shortId + "`.");
    }

    /// <summary>Whether the deliveries of the new webhook travel unencrypted: its address uses <c>http</c>.</summary>
    /// <param name="createdUrl">The URL the server stored.</param>
    /// <param name="url">The address as sent, used when the stored one does not parse.</param>
    /// <returns><see langword="true"/> for an <c>http</c> address.</returns>
    private static bool IsPlainHttp(string createdUrl, Uri url)
    {
        string scheme = Uri.TryCreate(createdUrl, UriKind.Absolute, out Uri? stored) ? stored.Scheme : url.Scheme;
        return string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
    }
}
