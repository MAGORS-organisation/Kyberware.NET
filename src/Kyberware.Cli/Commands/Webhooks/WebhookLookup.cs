using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// Finds the webhook a <see cref="WebhookReference"/> names in the webhook list
/// (<c>GET /api/v1/webhooks?include_deleted=true</c>), which it reads once and keeps for the rest of the command.
/// </summary>
/// <remarks>
/// <para>
/// A whole id must equal a listed id; a short form matches the ids that end with its hex digits
/// (<see cref="ShortId.Match{T}(IReadOnlyList{T}, Func{T, Guid}, string)"/>).
/// </para>
/// <para>
/// A URL matches a webhook whose URL is the same text, else the same address (<see cref="SameAddress"/>). An
/// address matches a webhook whose <see cref="WebhookDisplay.ShortUrl"/> is the same text, else the same text
/// ignoring case, else, for a text without <c>/</c>, the same host (<see cref="SameHost"/>). These steps run
/// over the active webhooks first and only when they find none over the removed ones; the first step that finds
/// any decides. An ambiguous reference is refused, never guessed.
/// </para>
/// </remarks>
internal sealed class WebhookLookup
{
    /// <summary>The hint of a webhook that is not there.</summary>
    public const string ListHint = "`kyberware webhooks list --all` shows the webhooks.";

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Builds the failure for a 403 of the list, the access-denied factory of the command.</summary>
    private readonly Func<Exception?, CliException> _forbidden;

    /// <summary>The webhook list once it was read; <see langword="null"/> before.</summary>
    private IReadOnlyList<WebhookResponse>? _webhooks;

    /// <summary>Creates a lookup.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="forbidden">
    /// The access-denied factory of the command, for a 403 of the list: <c>AccessDenied.ReadWebhooks</c> or
    /// <c>AccessDenied.ChangeWebhooks</c>.
    /// </param>
    public WebhookLookup(KyberwareApiClient api, Func<Exception?, CliException> forbidden)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(forbidden);

        _api = api;
        _forbidden = forbidden;
    }

    /// <summary>
    /// Every webhook of the workspace, removed ones included, newest first as the server lists them. The first
    /// call reads them (a 429 is waited out); later calls return the same list.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The webhooks.</returns>
    /// <exception cref="CliException">The key may not read the webhooks (the forbidden factory), or the server could not be reached.</exception>
    /// <exception cref="KyberwareApiException">The server refused the request otherwise.</exception>
    public async Task<IReadOnlyList<WebhookResponse>> ListAsync(CancellationToken cancellationToken)
    {
        if (_webhooks is not null)
        {
            return _webhooks;
        }

        IReadOnlyList<WebhookResponse> listed;
        try
        {
            listed = (await _api.GetListAsync<WebhookResponse>(
                WebhookApi.Webhooks,
                new Dictionary<string, string?>(StringComparer.Ordinal) { [WebhookApi.IncludeDeleted] = "true" },
                cancellationToken,
                retryOnRateLimit: true)).Items;
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw _forbidden(ex);
        }

        _webhooks = listed;
        return listed;
    }

    /// <summary>Finds the webhook a reference names.</summary>
    /// <param name="reference">The reference, read with <see cref="WebhookReference.Parse"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The webhook, which may be removed.</returns>
    /// <exception cref="CliException">
    /// No webhook matches (exit code <see cref="ExitCodes.NotFound"/>), several do (exit code
    /// <see cref="ExitCodes.Usage"/>), the key may not read the webhooks, or the server could not be reached.
    /// </exception>
    /// <exception cref="KyberwareApiException">The server refused the list otherwise.</exception>
    public async Task<WebhookResponse> ResolveAsync(WebhookReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        IReadOnlyList<WebhookResponse> webhooks = await ListAsync(cancellationToken);
        return reference.Kind switch
        {
            WebhookReferenceKind.Id => ById(webhooks, reference),
            WebhookReferenceKind.Short => ByShortId(webhooks, reference.Text),
            _ => ByAddress(webhooks, reference),
        };
    }

    /// <summary>
    /// Whether two URLs name the same address: both absolute, the same scheme and ASCII host ignoring case, the
    /// same port, and the same path, query and fragment (ordinal).
    /// </summary>
    /// <param name="first">A URL.</param>
    /// <param name="second">Another URL.</param>
    /// <returns><see langword="true"/> when they name the same address.</returns>
    public static bool SameAddress(string first, string second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        if (!Uri.TryCreate(first, UriKind.Absolute, out Uri? one) || !Uri.TryCreate(second, UriKind.Absolute, out Uri? other))
        {
            return false;
        }

        if (!string.Equals(one.Scheme, other.Scheme, StringComparison.OrdinalIgnoreCase)
            || one.Port != other.Port
            || !string.Equals(one.PathAndQuery + one.Fragment, other.PathAndQuery + other.Fragment, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            return string.Equals(one.IdnHost, other.IdnHost, StringComparison.OrdinalIgnoreCase);
        }
        catch (UriFormatException)
        {
            // A Unicode host without an ASCII form names no address that can be compared.
            return false;
        }
    }

    /// <summary>
    /// Whether a text names the host of a webhook URL: its host (<see cref="WebhookDisplay.Host"/>), or its
    /// address up to the first <c>/</c> (the host with a port that is not the scheme's default), ignoring case.
    /// So the host that <c>webhooks remove</c> asks to type also names the webhook.
    /// </summary>
    /// <param name="url">The webhook URL.</param>
    /// <param name="text">The text as typed, trimmed.</param>
    /// <returns><see langword="true"/> when the text names the host.</returns>
    public static bool SameHost(string url, string text)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(text);

        if (string.Equals(WebhookDisplay.Host(url), text, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string address = WebhookDisplay.ShortUrl(url);
        int slash = address.IndexOf('/', StringComparison.Ordinal);
        string hostAndPort = slash < 0 ? address : address[..slash];
        return string.Equals(hostAndPort, text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The webhook with a whole id.</summary>
    /// <param name="webhooks">The webhooks.</param>
    /// <param name="reference">The reference.</param>
    /// <returns>The webhook.</returns>
    /// <exception cref="CliException">No webhook has the id (exit code <see cref="ExitCodes.NotFound"/>).</exception>
    private static WebhookResponse ById(IReadOnlyList<WebhookResponse> webhooks, WebhookReference reference)
    {
        Guid id = reference.Id ?? throw new ArgumentException("An id reference carries its id.", nameof(reference));
        foreach (WebhookResponse webhook in webhooks)
        {
            if (webhook.Id == id)
            {
                return webhook;
            }
        }

        throw new CliException(
            "There is no webhook with the id " + id.ToString("D", CultureInfo.InvariantCulture) + " in this workspace.",
            ExitCodes.NotFound,
            ListHint);
    }

    /// <summary>The webhook whose id ends with a short form.</summary>
    /// <param name="webhooks">The webhooks.</param>
    /// <param name="text">The short form, trimmed.</param>
    /// <returns>The webhook.</returns>
    /// <exception cref="CliException">None matches (exit code 3), or several do (exit code 2).</exception>
    private static WebhookResponse ByShortId(IReadOnlyList<WebhookResponse> webhooks, string text)
    {
        IReadOnlyList<WebhookResponse> matches = ShortId.Match(webhooks, webhook => webhook.Id, text);
        string shown = WebhookText.Echo(text);
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new CliException(
                "No webhook of this workspace has an id that ends with " + shown + ".",
                ExitCodes.NotFound,
                "`kyberware webhooks list --all --json` shows the whole ids."),
            _ => throw new CliException(
                "Several webhooks have ids that end with " + shown + ": "
                    + string.Join(", ", matches.Select(webhook => webhook.Id.ToString("D", CultureInfo.InvariantCulture))) + ".",
                ExitCodes.Usage,
                "Name the webhook by its whole id."),
        };
    }

    /// <summary>The webhook a URL or an address names: the active webhooks first, then the removed ones.</summary>
    /// <param name="webhooks">The webhooks.</param>
    /// <param name="reference">The reference, of kind <see cref="WebhookReferenceKind.Url"/> or <see cref="WebhookReferenceKind.Address"/>.</param>
    /// <returns>The webhook.</returns>
    /// <exception cref="CliException">None matches (exit code 3), or several do (exit code 2).</exception>
    private static WebhookResponse ByAddress(IReadOnlyList<WebhookResponse> webhooks, WebhookReference reference)
    {
        string text = reference.Text;
        List<AddressStep> steps = [];
        if (reference.Kind == WebhookReferenceKind.Url)
        {
            steps.Add(new AddressStep(webhook => string.Equals(webhook.Url, text, StringComparison.Ordinal), ByHost: false));
            steps.Add(new AddressStep(webhook => SameAddress(webhook.Url ?? string.Empty, text), ByHost: false));
        }
        else
        {
            steps.Add(new AddressStep(webhook => string.Equals(WebhookText.Address(webhook), text, StringComparison.Ordinal), ByHost: false));
            steps.Add(new AddressStep(
                webhook => string.Equals(WebhookText.Address(webhook), text, StringComparison.OrdinalIgnoreCase),
                ByHost: false));
            if (!text.Contains('/', StringComparison.Ordinal))
            {
                steps.Add(new AddressStep(webhook => SameHost(webhook.Url ?? string.Empty, text), ByHost: true));
            }
        }

        WebhookResponse? found = FindFirst([.. webhooks.Where(webhook => webhook.IsActive)], steps, text)
            ?? FindFirst([.. webhooks.Where(webhook => !webhook.IsActive)], steps, text);
        return found ?? throw new CliException(
            "No webhook of this workspace has the address " + WebhookText.Echo(text) + ".",
            ExitCodes.NotFound,
            "`kyberware webhooks list --all` shows the webhooks and their addresses.");
    }

    /// <summary>Runs the steps of an address over a group of webhooks; the first step that finds any decides.</summary>
    /// <param name="group">The active or the removed webhooks, in list order.</param>
    /// <param name="steps">The steps, in order.</param>
    /// <param name="text">The text as typed, trimmed.</param>
    /// <returns>The one webhook found, or <see langword="null"/> when no step finds any.</returns>
    /// <exception cref="CliException">A step finds several (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static WebhookResponse? FindFirst(IReadOnlyList<WebhookResponse> group, List<AddressStep> steps, string text)
    {
        foreach (AddressStep step in steps)
        {
            WebhookResponse[] found = [.. group.Where(step.Matches)];
            if (found.Length == 1)
            {
                return found[0];
            }

            if (found.Length > 1)
            {
                throw Several(found, text, step.ByHost);
            }
        }

        return null;
    }

    /// <summary>The failure for an address or a host that several webhooks share.</summary>
    /// <param name="found">The webhooks, in list order.</param>
    /// <param name="text">The text as typed, trimmed.</param>
    /// <param name="byHost">Whether the host match found them.</param>
    /// <returns>The failure, exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException Several(WebhookResponse[] found, string text, bool byHost)
    {
        if (byHost)
        {
            return new CliException(
                "Several webhooks use the host " + WebhookText.Echo(text) + ": " + string.Join(", ", found.Select(WebhookText.Label)) + ".",
                ExitCodes.Usage,
                "Name one of them by its id or its whole address; `kyberware webhooks list` shows which is which.");
        }

        return new CliException(
            "Several webhooks have the address " + WebhookText.Address(found[0]) + ": "
                + string.Join(", ", found.Select(webhook => ShortId.Of(webhook.Id))) + ".",
            ExitCodes.Usage,
            "Name one of them by its id; `kyberware webhooks list` shows which is which.");
    }

    /// <summary>One step of the address match.</summary>
    /// <param name="Matches">Whether a webhook matches the text.</param>
    /// <param name="ByHost">Whether the step is the host match, which words its "several" answer by host.</param>
    private sealed record AddressStep(Func<WebhookResponse, bool> Matches, bool ByHost);
}
