using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// A <c>&lt;webhook&gt;</c> argument (or <c>--webhook</c> value) read without the server: what kind of
/// reference it is, its trimmed text and, for a whole id, the id. <see cref="WebhookLookup"/> finds the
/// webhook it names.
/// </summary>
/// <param name="Kind">The kind of reference.</param>
/// <param name="Text">The text as typed, trimmed.</param>
/// <param name="Id">The id of a <see cref="WebhookReferenceKind.Id"/> reference; <see langword="null"/> otherwise.</param>
internal sealed record WebhookReference(WebhookReferenceKind Kind, string Text, Guid? Id)
{
    /// <summary>
    /// Reads a reference. The first match wins: a whole id; a text with <c>://</c> (a URL); a text with
    /// <c>.</c>, <c>/</c> or <c>:</c> (an address or a host); a short form of an id; a host without a dot, for
    /// example a service in the same Docker network. Runs before the profile is read, so a usage error needs no
    /// server.
    /// </summary>
    /// <param name="text">The text as typed, or <see langword="null"/>.</param>
    /// <returns>The reference.</returns>
    /// <exception cref="CliException">
    /// The text is empty, has too few hex digits for a short id, or is neither an id, a URL nor a host (exit code
    /// <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static WebhookReference Parse(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new CliException(
                "Name the webhook by its id or its URL, for example https://hooks.example.com/kyberware.",
                ExitCodes.Usage);
        }

        if (Guid.TryParse(trimmed, out Guid id))
        {
            return new WebhookReference(WebhookReferenceKind.Id, trimmed, id);
        }

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            return new WebhookReference(WebhookReferenceKind.Url, trimmed, null);
        }

        if (trimmed.Contains('.', StringComparison.Ordinal)
            || trimmed.Contains('/', StringComparison.Ordinal)
            || trimmed.Contains(':', StringComparison.Ordinal))
        {
            return new WebhookReference(WebhookReferenceKind.Address, trimmed, null);
        }

        if (ShortId.IsShortForm(trimmed))
        {
            return new WebhookReference(WebhookReferenceKind.Short, trimmed, null);
        }

        if (ShortId.IsTooShort(trimmed))
        {
            throw new CliException("Name the webhook by its id or at least the last 8 characters of it.", ExitCodes.Usage);
        }

        // A pasted API key has only characters that a host can have too.
        if (Uri.CheckHostName(trimmed) == UriHostNameType.Dns && !ApiKeyShape.LooksLikeKey(trimmed))
        {
            return new WebhookReference(WebhookReferenceKind.Address, trimmed, null);
        }

        throw new CliException(
            "\"" + WebhookText.Echo(trimmed) + "\" is not a webhook id or URL.",
            ExitCodes.Usage,
            "`kyberware webhooks list` shows the ids and URLs.");
    }
}
