using Kyberware.Cli.Apps;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps.SdkKeys;

/// <summary>
/// Finds the SDK key the <c>&lt;key&gt;</c> argument of <c>kyberware apps sdk-keys revoke</c> names: its
/// id, its 8-character prefix (compared ordinally) or the whole key, which stands for its prefix. The
/// keys of the app are read with <c>GET /api/v1/apps/{id}/sdk-keys</c>, revoked keys included.
/// </summary>
/// <remarks>
/// <para>
/// The argument is read before any request (<see cref="Parse"/>): a whole key is recognized by the
/// shape every Kyberware key has, so the command can warn at once that it ended up on a command line,
/// and a value that looks like part of a key is refused once the app is known, because the hint names
/// the app.
/// </para>
/// <para>
/// Every message that repeats the argument passes it through <see cref="ApiKeyShape.RedactKeys"/>, so a
/// key pasted by mistake is never printed.
/// </para>
/// </remarks>
internal sealed class SdkKeyLookup
{
    /// <summary>
    /// The warning when a whole key was given and nothing was revoked: the key stays in the shell
    /// history while it may still work.
    /// </summary>
    public const string HistoryWarning = "The whole key is now in your shell history; if it still works anywhere, revoke it there.";

    /// <summary>Creates the lookup of a parsed argument.</summary>
    /// <param name="text">The text to look for: the prefix of a whole key, else the trimmed argument.</param>
    /// <param name="isWholeKey">Whether the argument is a whole key.</param>
    /// <param name="isPartialKey">Whether the argument looks like part of a key.</param>
    private SdkKeyLookup(string text, bool isWholeKey, bool isPartialKey)
    {
        Text = text;
        IsWholeKey = isWholeKey;
        IsPartialKey = isPartialKey;
    }

    /// <summary>The text to look for: the prefix of a whole key, else the argument trimmed.</summary>
    public string Text { get; }

    /// <summary>Whether the argument is a whole key (<see cref="ApiKeyShape.TryGetPrefix"/> read its prefix).</summary>
    public bool IsWholeKey { get; }

    /// <summary>Whether the argument looks like part of a key without being a whole one.</summary>
    public bool IsPartialKey { get; }

    /// <summary>
    /// The warning after a whole key was given:
    /// <c>Name keys by their prefix (&lt;prefix&gt;): a whole key on a command line can end up in the shell history.</c>
    /// </summary>
    public string WholeKeyWarning =>
        "Name keys by their prefix (" + Text + "): a whole key on a command line can end up in the shell history.";

    /// <summary>Reads the argument, without a request.</summary>
    /// <param name="reference">The argument as typed.</param>
    /// <returns>The lookup.</returns>
    public static SdkKeyLookup Parse(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        string text = reference.Trim();
        if (ApiKeyShape.TryGetPrefix(text, out string? prefix))
        {
            return new SdkKeyLookup(prefix, isWholeKey: true, isPartialKey: false);
        }

        return new SdkKeyLookup(text, isWholeKey: false, isPartialKey: ApiKeyShape.LooksLikeKey(text));
    }

    /// <summary>Reads the keys of an app and finds the one the argument names.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="app">The app.</param>
    /// <param name="appReference">How commands name the app (<c>AppDisplay.Reference</c>), for the messages.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The key; an active one when an active and a revoked key share the prefix.</returns>
    /// <exception cref="CliException">
    /// The argument is empty or part of a key (exit code <see cref="ExitCodes.Usage"/>); the app has no
    /// such key (exit code <see cref="ExitCodes.NotFound"/>); or the key in use may not list the keys
    /// (<see cref="AccessDenied.ChangeApps"/>, exit code <see cref="ExitCodes.Unauthorized"/>: the lookup
    /// serves the revocation).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server refused the list for another reason, for example 404 for an app removed meanwhile.</exception>
    public async Task<SdkKeyResponse> FindAsync(
        KyberwareApiClient api,
        AppResponse app,
        string appReference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(appReference);

        string listCommand = "kyberware apps sdk-keys list " + appReference;
        if (Text.Length == 0)
        {
            throw new CliException(
                "Name the SDK key by its prefix or id.",
                ExitCodes.Usage,
                "`" + listCommand + "` shows the prefixes.");
        }

        if (IsPartialKey)
        {
            throw new CliException(
                "This looks like part of a key, not a whole key or a prefix.",
                ExitCodes.Usage,
                "Name the key by its prefix; `" + listCommand + "` shows the prefixes.");
        }

        PagedResponse<SdkKeyResponse> page;
        try
        {
            page = await api.GetAsync<PagedResponse<SdkKeyResponse>>(AppApi.SdkKeys(app.Id), null, cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeApps(ex);
        }

        return Find(page.Items, Text)
            ?? throw new CliException(
                "App " + appReference + " has no SDK key " + TerminalText.Reveal(ApiKeyShape.RedactKeys(Text)) + ".",
                ExitCodes.NotFound,
                "`" + listCommand + "` shows its keys.");
    }

    /// <summary>Finds a key in a list by id or prefix.</summary>
    /// <param name="keys">The keys of the app, revoked ones included.</param>
    /// <param name="text">The id or the prefix.</param>
    /// <returns>The key, or <see langword="null"/> when none matches.</returns>
    internal static SdkKeyResponse? Find(IReadOnlyList<SdkKeyResponse> keys, string text)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(text);

        if (Guid.TryParse(text, out Guid id))
        {
            return keys.FirstOrDefault(key => key.Id == id);
        }

        SdkKeyResponse[] matches = [.. keys.Where(key => string.Equals(key.Prefix, text, StringComparison.Ordinal))];
        return matches.FirstOrDefault(key => key.IsActive) ?? (matches.Length > 0 ? matches[0] : null);
    }
}
