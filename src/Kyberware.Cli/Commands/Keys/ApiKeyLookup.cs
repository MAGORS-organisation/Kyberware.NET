using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Keys;

/// <summary>
/// Finds the API key a <c>&lt;key&gt;</c> argument names: its id, its prefix, the whole key (taken as its
/// prefix), or its name. The key list is read with revoked keys included
/// (<c>GET /api/v1/api-keys?includeRevoked=true</c>) on every lookup, also for an id, so the command
/// sees the state of every other key as well.
/// </summary>
/// <remarks>
/// <para>
/// The order is: an id; a prefix, compared ordinally; a name, trimmed and compared ignoring case, first
/// among the keys that are not revoked and then among the revoked ones. Two keys of the same name in
/// the group that decides are refused, so a name never picks one of them by chance.
/// </para>
/// <para>
/// Every message that repeats the argument passes it through <see cref="ApiKeyShape.RedactKeys"/>, so a
/// key pasted by mistake is never printed, and then through <see cref="TerminalText.Reveal"/>, so an
/// invisible character shows. A 403 on the list is <see cref="AccessDenied.RevokeKeys"/>: the lookup only
/// serves <c>kyberware keys revoke</c>.
/// </para>
/// </remarks>
internal sealed class ApiKeyLookup
{
    /// <summary>The hint of every key that cannot be found.</summary>
    public const string ListHint = "`kyberware keys list --all` shows the keys.";

    /// <summary>
    /// The warning when a whole key was given and nothing was revoked: the key stays in the shell
    /// history while it may still work.
    /// </summary>
    public const string HistoryWarning = "The whole key is now in your shell history; if it still works anywhere, revoke it there.";

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Creates the lookup.</summary>
    /// <param name="api">The API client.</param>
    public ApiKeyLookup(KyberwareApiClient api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
    }

    /// <summary>The keys the last <see cref="ResolveAsync"/> read, revoked ones included; empty before.</summary>
    public IReadOnlyList<ApiKeyResponse> Keys { get; private set; } = [];

    /// <summary>The prefix of a whole key given as the argument.</summary>
    /// <param name="reference">The argument as typed.</param>
    /// <returns>The prefix when the argument, trimmed, is a whole API key; otherwise <see langword="null"/>.</returns>
    public static string? WholeKeyPrefix(string? reference) =>
        ApiKeyShape.TryGetPrefix(reference?.Trim(), out string? prefix) ? prefix : null;

    /// <summary>The warning after a whole key was given as the argument.</summary>
    /// <param name="prefix">Its prefix.</param>
    /// <returns><c>Name keys by their prefix (&lt;prefix&gt;): a whole key on a command line can end up in the shell history.</c></returns>
    public static string WholeKeyWarning(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        return "Name keys by their prefix (" + prefix + "): a whole key on a command line can end up in the shell history.";
    }

    /// <summary>Reads the key list and finds the key the argument names.</summary>
    /// <param name="reference">The argument: an id, a prefix, a whole key or a name.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The key; <see cref="Keys"/> then holds the whole list.</returns>
    /// <exception cref="CliException">
    /// The argument is empty or part of a key (exit code <see cref="ExitCodes.Usage"/>); several keys
    /// have the name (exit code <see cref="ExitCodes.Usage"/>); no key matches (exit code
    /// <see cref="ExitCodes.NotFound"/>); or the key in use may not list keys
    /// (<see cref="AccessDenied.RevokeKeys"/>, exit code <see cref="ExitCodes.Unauthorized"/>).
    /// </exception>
    public async Task<ApiKeyResponse> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        string text = Normalize(reference);
        Keys = await ListAsync(cancellationToken);
        return Find(Keys, text);
    }

    /// <summary>
    /// Checks the argument before any request: an empty one and part of a key are refused; a whole key
    /// stands for its prefix.
    /// </summary>
    /// <param name="reference">The argument as typed.</param>
    /// <returns>The text to look for: the trimmed argument, or the prefix of a whole key.</returns>
    /// <exception cref="CliException">The argument is empty or part of a key (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string Normalize(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        string text = reference.Trim();
        if (text.Length == 0)
        {
            throw new CliException(
                "Name the API key by its name, prefix or id.",
                ExitCodes.Usage,
                ListHint);
        }

        if (ApiKeyShape.TryGetPrefix(text, out string? prefix))
        {
            return prefix;
        }

        if (ApiKeyShape.LooksLikeKey(text))
        {
            throw new CliException(
                "This looks like part of a key, not a whole key or a prefix.",
                ExitCodes.Usage,
                "Name the key by its prefix; `kyberware keys list` shows the prefixes.");
        }

        return text;
    }

    /// <summary>Finds a key in a list by id, prefix or name.</summary>
    /// <param name="keys">The keys, revoked ones included.</param>
    /// <param name="text">The text to look for, as <see cref="Normalize"/> returns it.</param>
    /// <returns>The key.</returns>
    /// <exception cref="CliException">
    /// Several keys of the deciding group have the name (exit code <see cref="ExitCodes.Usage"/>), or no
    /// key matches (exit code <see cref="ExitCodes.NotFound"/>).
    /// </exception>
    public static ApiKeyResponse Find(IReadOnlyList<ApiKeyResponse> keys, string text)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(text);

        if (Guid.TryParse(text, out Guid id) && keys.FirstOrDefault(key => key.Id == id) is { } byId)
        {
            return byId;
        }

        List<ApiKeyResponse> byPrefix = keys.Where(key => string.Equals(key.Prefix, text, StringComparison.Ordinal)).ToList();
        if (byPrefix.Count > 0)
        {
            return byPrefix.FirstOrDefault(key => key.RevokedAt is null) ?? byPrefix[0];
        }

        List<ApiKeyResponse> named = keys
            .Where(key => string.Equals((key.Name ?? string.Empty).Trim(), text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        List<ApiKeyResponse> active = named.Where(key => key.RevokedAt is null).ToList();
        List<ApiKeyResponse> group = active.Count > 0 ? active : named;
        if (group.Count == 1)
        {
            return group[0];
        }

        if (group.Count > 1)
        {
            throw new CliException(
                "Several API keys are named \"" + Echo(text) + "\": " + string.Join(", ", group.Select(key => key.Prefix)) + ".",
                ExitCodes.Usage,
                "Use the prefix, for example `kyberware keys revoke " + group[0].Prefix + "`.");
        }

        throw new CliException(
            "There is no API key with the name, prefix or id " + Echo(text) + ".",
            ExitCodes.NotFound,
            ListHint);
    }

    /// <summary>
    /// Reads the key list with revoked keys included. A 403 becomes <see cref="AccessDenied.RevokeKeys"/>:
    /// the lookup only serves the revocation.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The keys, newest first.</returns>
    private async Task<IReadOnlyList<ApiKeyResponse>> ListAsync(CancellationToken cancellationToken)
    {
        try
        {
            PagedResponse<ApiKeyResponse> page = await _api.GetAsync<PagedResponse<ApiKeyResponse>>(
                ApiKeyApi.ApiKeys,
                new Dictionary<string, string?>(StringComparer.Ordinal) { [ApiKeyApi.IncludeRevoked] = "true" },
                cancellationToken);
            return page.Items;
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.RevokeKeys(ex);
        }
    }

    /// <summary>A typed text as messages repeat it: keys redacted, invisible characters shown.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The text to print.</returns>
    private static string Echo(string text) => TerminalText.Reveal(ApiKeyShape.RedactKeys(text));
}
