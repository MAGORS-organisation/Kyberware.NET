using System.Globalization;
using System.Text;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Keeps a profile's sign-in in a credential store as a head entry and up to 8 chunk entries, so tokens longer than
/// one entry fit, and a write that broke off half way is never read as a session.
/// </summary>
/// <remarks>
/// <para>
/// The head <c>&lt;profile&gt;.oidc</c> reads <c>kyberware-oidc 1 &lt;session id&gt; &lt;generation&gt;
/// &lt;chunks&gt; &lt;access length&gt; &lt;refresh length&gt; &lt;expires at&gt;</c>: the session id is 16 and the
/// generation 8 lower-case hexadecimal digits, the numbers are decimal, a refresh length of 0 means no refresh token
/// and an expiry of 0 (Unix seconds) means not known. Each chunk <c>&lt;profile&gt;.oidc-&lt;n&gt;</c> reads
/// <c>&lt;generation&gt;:&lt;slice&gt;</c>; the slices together are the access token followed by the refresh token.
/// </para>
/// <para>
/// A write stores a new generation: the chunks first, then the head, then removes the chunks the head no longer
/// names. A reader that finds a chunk of another generation knows the entries are torn. The caller holds the
/// profile's <see cref="RefreshLock"/> while it writes.
/// </para>
/// </remarks>
internal sealed class OidcSessionStore
{
    /// <summary>The first field of a head.</summary>
    private const string HeadMagic = "kyberware-oidc";

    /// <summary>The version of the head layout.</summary>
    private const string LayoutVersion = "1";

    /// <summary>The number of fields of a head.</summary>
    private const int HeadFields = 8;

    /// <summary>The profile the entries belong to.</summary>
    private readonly string _profile;

    /// <summary>Creates the store of one profile's sign-in.</summary>
    /// <param name="store">The credential store the profile uses.</param>
    /// <param name="profile">A valid profile name.</param>
    /// <exception cref="CliException">The profile name is not valid (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public OidcSessionStore(ICredentialStore store, string profile)
    {
        ArgumentNullException.ThrowIfNull(store);
        ProfileNames.EnsureValid(profile);
        Store = store;
        _profile = profile;
    }

    /// <summary>The credential store that holds the entries.</summary>
    public ICredentialStore Store { get; }

    /// <summary>The name of the head entry, <c>&lt;profile&gt;.oidc</c>.</summary>
    private string HeadEntry => ProfileNames.Entry(_profile, OidcConstants.HeadSuffix);

    /// <summary>Reads the profile's session.</summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The session, or why there is none.</returns>
    /// <exception cref="CliException">The credential store failed.</exception>
    public async Task<OidcSessionRead> ReadAsync(CancellationToken cancellationToken)
    {
        string? text = await Store.ReadAsync(HeadEntry, cancellationToken);
        if (text is null)
        {
            return new OidcSessionRead(OidcSessionState.None, null, null);
        }

        if (!TryParseHead(text, out Head? head))
        {
            return new OidcSessionRead(OidcSessionState.Unreadable, null, null);
        }

        OidcSessionRead unreadable = new(OidcSessionState.Unreadable, null, head.SessionId);
        string prefix = head.Generation + ":";
        StringBuilder tokens = new();
        for (int number = 1; number <= head.Chunks; number++)
        {
            string? chunk = await Store.ReadAsync(ChunkEntry(number), cancellationToken);
            if (chunk is null || !chunk.StartsWith(prefix, StringComparison.Ordinal))
            {
                return unreadable;
            }

            tokens.Append(chunk, prefix.Length, chunk.Length - prefix.Length);
        }

        if (tokens.Length != head.AccessLength + head.RefreshLength)
        {
            return unreadable;
        }

        string all = tokens.ToString();
        OidcSession session = new(
            head.SessionId,
            all[..head.AccessLength],
            head.RefreshLength > 0 ? all[head.AccessLength..] : null,
            head.ExpiresAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(head.ExpiresAt) : null);
        return new OidcSessionRead(OidcSessionState.Read, session, head.SessionId);
    }

    /// <summary>Writes a session as a new generation, replacing what the entries held.</summary>
    /// <param name="session">The session.</param>
    /// <param name="cancellationToken">Cancels writing.</param>
    /// <returns>A task that completes when the session is stored.</returns>
    /// <exception cref="CliException">
    /// The tokens are too long to store (exit code <see cref="ExitCodes.InvalidData"/>), or the credential store failed.
    /// </exception>
    public async Task WriteAsync(OidcSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!IsHex(session.SessionId, 16))
        {
            throw new ArgumentException("A session id has 16 lower-case hexadecimal digits.", nameof(session));
        }

        ArgumentException.ThrowIfNullOrEmpty(session.AccessToken, nameof(session));

        string all = session.AccessToken + (session.RefreshToken ?? string.Empty);
        if (all.Length > OidcConstants.MaxTokenCharacters)
        {
            throw OidcTokens.TooLong(all.Length);
        }

        string generation = OidcRandom.Hex(8);
        int length = OidcConstants.ChunkLength;
        int chunks = (all.Length + length - 1) / length;
        for (int number = 1; number <= chunks; number++)
        {
            int start = (number - 1) * length;
            string slice = all.Substring(start, Math.Min(length, all.Length - start));
            await Store.SaveAsync(ChunkEntry(number), generation + ":" + slice, cancellationToken);
        }

        string head = string.Join(
            ' ',
            HeadMagic,
            LayoutVersion,
            session.SessionId,
            generation,
            chunks.ToString(CultureInfo.InvariantCulture),
            session.AccessToken.Length.ToString(CultureInfo.InvariantCulture),
            (session.RefreshToken?.Length ?? 0).ToString(CultureInfo.InvariantCulture),
            Math.Max(0, session.ExpiresAt?.ToUnixTimeSeconds() ?? 0).ToString(CultureInfo.InvariantCulture));
        await Store.SaveAsync(HeadEntry, head, cancellationToken);

        for (int number = chunks + 1; number <= OidcConstants.MaxChunks; number++)
        {
            _ = await Store.DeleteAsync(ChunkEntry(number), cancellationToken);
        }
    }

    /// <summary>
    /// Removes the profile's session, but only one the profile can show is its own: keyring entries are named after the
    /// profile alone, so another configuration directory may use them.
    /// </summary>
    /// <param name="recordedSessionId">The session id <c>config.json</c> records, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels reading and removing.</param>
    /// <returns>
    /// <see cref="StoredKeyRemoval.NotStored"/> without a head; <see cref="StoredKeyRemoval.NotRecorded"/> when
    /// nothing is recorded; <see cref="StoredKeyRemoval.Removed"/> for the recorded session, and for a head that does
    /// not parse in the file store, whose folder belongs to this configuration directory;
    /// <see cref="StoredKeyRemoval.DifferentKey"/> otherwise. Chunks are removed only with their head.
    /// </returns>
    /// <exception cref="CliException">The credential store failed.</exception>
    public async Task<StoredKeyRemoval> RemoveAsync(string? recordedSessionId, CancellationToken cancellationToken)
    {
        string? text = await Store.ReadAsync(HeadEntry, cancellationToken);
        if (text is null)
        {
            return StoredKeyRemoval.NotStored;
        }

        if (recordedSessionId is null)
        {
            return StoredKeyRemoval.NotRecorded;
        }

        bool own = TryParseHead(text, out Head? head)
            ? string.Equals(head.SessionId, recordedSessionId, StringComparison.Ordinal)
            : Store is FileCredentialStore;
        if (!own)
        {
            return StoredKeyRemoval.DifferentKey;
        }

        foreach (string entry in Entries())
        {
            _ = await Store.DeleteAsync(entry, cancellationToken);
        }

        return StoredKeyRemoval.Removed;
    }

    /// <summary>Reads the head and chunks 1 to 8 as they are, to put them back later.</summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The entries that exist.</returns>
    /// <exception cref="CliException">The credential store failed.</exception>
    public async Task<OidcStoreSnapshot> SnapshotAsync(CancellationToken cancellationToken)
    {
        List<KeyValuePair<string, string>> entries = [];
        foreach (string entry in Entries())
        {
            if (await Store.ReadAsync(entry, cancellationToken) is { } value)
            {
                entries.Add(new KeyValuePair<string, string>(entry, value));
            }
        }

        return new OidcStoreSnapshot(entries);
    }

    /// <summary>
    /// Puts a snapshot back: writes its entries and removes those it did not hold. Without a head in the snapshot the
    /// head goes first, so nothing reads half a session meanwhile.
    /// </summary>
    /// <param name="snapshot">The snapshot.</param>
    /// <param name="cancellationToken">Cancels writing.</param>
    /// <returns>A task that completes when the entries are back.</returns>
    /// <exception cref="CliException">The credential store failed.</exception>
    public async Task RestoreAsync(OidcStoreSnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Dictionary<string, string> held = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> entry in snapshot.Entries)
        {
            held[entry.Key] = entry.Value;
        }

        string headEntry = HeadEntry;
        if (!held.TryGetValue(headEntry, out string? head))
        {
            _ = await Store.DeleteAsync(headEntry, cancellationToken);
        }

        for (int number = 1; number <= OidcConstants.MaxChunks; number++)
        {
            string entry = ChunkEntry(number);
            if (held.TryGetValue(entry, out string? value))
            {
                await Store.SaveAsync(entry, value, cancellationToken);
            }
            else
            {
                _ = await Store.DeleteAsync(entry, cancellationToken);
            }
        }

        if (head is not null)
        {
            await Store.SaveAsync(headEntry, head, cancellationToken);
        }
    }

    /// <summary>The name of a chunk entry, <c>&lt;profile&gt;.oidc-&lt;n&gt;</c>.</summary>
    /// <param name="number">The chunk number, 1 to 8.</param>
    /// <returns>The entry name.</returns>
    private string ChunkEntry(int number) =>
        ProfileNames.Entry(_profile, OidcConstants.ChunkSuffixPrefix + number.ToString(CultureInfo.InvariantCulture));

    /// <summary>The head and every chunk entry, the head first.</summary>
    /// <returns>The entry names.</returns>
    private List<string> Entries()
    {
        List<string> entries = [HeadEntry];
        for (int number = 1; number <= OidcConstants.MaxChunks; number++)
        {
            entries.Add(ChunkEntry(number));
        }

        return entries;
    }

    /// <summary>Reads a head: exactly the eight fields of the layout, single spaces, nothing else.</summary>
    /// <param name="text">The value of the head entry.</param>
    /// <param name="head">The head.</param>
    /// <returns><see langword="true"/> when the head parses.</returns>
    private static bool TryParseHead(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Head? head)
    {
        head = null;
        string[] fields = text.Split(' ');
        if (fields.Length != HeadFields
            || !string.Equals(fields[0], HeadMagic, StringComparison.Ordinal)
            || !string.Equals(fields[1], LayoutVersion, StringComparison.Ordinal)
            || !IsHex(fields[2], 16)
            || !IsHex(fields[3], 8)
            || !int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out int chunks)
            || chunks is < 1 or > OidcConstants.MaxChunks
            || !int.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out int accessLength)
            || accessLength < 1
            || !int.TryParse(fields[6], NumberStyles.None, CultureInfo.InvariantCulture, out int refreshLength)
            || !long.TryParse(fields[7], NumberStyles.None, CultureInfo.InvariantCulture, out long expiresAt)
            || expiresAt > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return false;
        }

        head = new Head(fields[2], fields[3], chunks, accessLength, refreshLength, expiresAt);
        return true;
    }

    /// <summary>Whether a text is a number of lower-case hexadecimal digits.</summary>
    /// <param name="text">The text.</param>
    /// <param name="length">The number of digits.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    private static bool IsHex(string text, int length) =>
        text.Length == length && text.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>A parsed head.</summary>
    /// <param name="SessionId">The session id.</param>
    /// <param name="Generation">The generation of the chunks.</param>
    /// <param name="Chunks">The number of chunks.</param>
    /// <param name="AccessLength">The length of the access token.</param>
    /// <param name="RefreshLength">The length of the refresh token, 0 for none.</param>
    /// <param name="ExpiresAt">When the access token expires, in Unix seconds, 0 for not known.</param>
    private sealed record Head(string SessionId, string Generation, int Chunks, int AccessLength, int RefreshLength, long ExpiresAt);
}
