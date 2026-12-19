using Kyberware.Domain.Links;

namespace Kyberware.Cli.Links;

/// <summary>
/// Reads the shared link options and merges them into current values. Combined options apply in the
/// order clear, remove, set, so <c>--clear-utm --utm utm_source=x</c> gives <c>{utm_source: x}</c> and
/// <c>--remove-utm k --utm k=v</c> keeps <c>k=v</c>.
/// </summary>
internal static class LinkOptionParsers
{
    /// <summary>The UTM key of <c>--utm-source</c>.</summary>
    public const string UtmSource = "utm_source";

    /// <summary>The UTM key of <c>--utm-medium</c>.</summary>
    public const string UtmMedium = "utm_medium";

    /// <summary>The UTM key of <c>--utm-campaign</c>.</summary>
    public const string UtmCampaign = "utm_campaign";

    /// <summary>
    /// Reads a repeatable list option: every value may hold a comma list; entries are trimmed and
    /// empty entries dropped.
    /// </summary>
    /// <param name="values">The values of the option, or <see langword="null"/> when it was not given.</param>
    /// <returns>The entries in order.</returns>
    public static IReadOnlyList<string> SplitList(IEnumerable<string>? values)
    {
        if (values is null)
        {
            return [];
        }

        List<string> entries = [];
        foreach (string value in values)
        {
            if (value is null)
            {
                continue;
            }

            foreach (string entry in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>
    /// Reads <c>--utm key=value</c> (repeatable, not split at commas: a UTM value may hold one) and the
    /// shortcuts <c>--utm-source</c>, <c>--utm-medium</c> and <c>--utm-campaign</c>.
    /// </summary>
    /// <param name="pairs">The values of <c>--utm</c>, or <see langword="null"/>.</param>
    /// <param name="source">The value of <c>--utm-source</c>, or <see langword="null"/>.</param>
    /// <param name="medium">The value of <c>--utm-medium</c>, or <see langword="null"/>.</param>
    /// <param name="campaign">The value of <c>--utm-campaign</c>, or <see langword="null"/>.</param>
    /// <param name="canRemove">
    /// Whether the command has <c>--remove-utm</c> (the <c>edit</c> commands), which the message about an
    /// empty shortcut then points to; the <c>create</c> commands say to leave the option out instead.
    /// </param>
    /// <returns>The keys to set and their values; keys keep their spelling and are compared exactly.</returns>
    /// <exception cref="CliException">
    /// A pair is not <c>key=value</c>, a key is set twice, or a shortcut is empty (exit code
    /// <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static Dictionary<string, string> ParseUtm(
        IEnumerable<string>? pairs,
        string? source,
        string? medium,
        string? campaign,
        bool canRemove)
    {
        Dictionary<string, string> utm = new(StringComparer.Ordinal);
        foreach (string pair in pairs ?? [])
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            string key = equals > 0 ? pair[..equals].Trim() : string.Empty;
            string value = equals > 0 ? pair[(equals + 1)..].Trim() : string.Empty;
            if (key.Length == 0 || value.Length == 0)
            {
                throw new CliException("--utm needs key=value, for example --utm utm_source=newsletter.", ExitCodes.Usage);
            }

            if (!utm.TryAdd(key, value))
            {
                throw new CliException(key + " is set twice by --utm.", ExitCodes.Usage);
            }
        }

        AddShortcut(utm, UtmSource, "--utm-source", source, canRemove);
        AddShortcut(utm, UtmMedium, "--utm-medium", medium, canRemove);
        AddShortcut(utm, UtmCampaign, "--utm-campaign", campaign, canRemove);
        return utm;
    }

    /// <summary>
    /// Merges tag options into the current tags: <paramref name="replace"/> (<c>--tags</c>) replaces
    /// them, then <paramref name="remove"/> (<c>--remove-tag</c>) drops tags, then <paramref name="add"/>
    /// (<c>--add-tag</c>) appends the ones not yet there. Tags are compared and returned the way the
    /// server stores them: trimmed, lower case, without duplicates, in order.
    /// </summary>
    /// <param name="current">The current tags.</param>
    /// <param name="replace">The replacement list, or <see langword="null"/> when <c>--tags</c> was not given.</param>
    /// <param name="add">The tags to add.</param>
    /// <param name="remove">The tags to remove.</param>
    /// <returns>The new tags.</returns>
    public static IReadOnlyList<string> ApplyTags(
        IReadOnlyList<string> current,
        IReadOnlyList<string>? replace,
        IReadOnlyList<string> add,
        IReadOnlyList<string> remove)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);

        List<string> tags = [];
        foreach (string tag in replace ?? current)
        {
            AddTag(tags, tag);
        }

        HashSet<string> removed = new(remove.Select(NormalizeTag), StringComparer.Ordinal);
        tags.RemoveAll(removed.Contains);

        foreach (string tag in add)
        {
            AddTag(tags, tag);
        }

        return tags;
    }

    /// <summary>
    /// Merges UTM options into the current parameters: <paramref name="clear"/> (<c>--clear-utm</c>)
    /// empties them, then <paramref name="remove"/> (<c>--remove-utm</c>) drops keys, then
    /// <paramref name="set"/> (<c>--utm</c> and the shortcuts) sets keys.
    /// </summary>
    /// <param name="current">The current parameters.</param>
    /// <param name="set">The keys to set.</param>
    /// <param name="remove">The keys to remove, compared exactly.</param>
    /// <param name="clear">Whether to start from no parameters.</param>
    /// <returns>The new parameters.</returns>
    public static IReadOnlyDictionary<string, string> ApplyUtm(
        IReadOnlyDictionary<string, string> current,
        IReadOnlyDictionary<string, string> set,
        IReadOnlyList<string> remove,
        bool clear)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(remove);

        Dictionary<string, string> utm = clear
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(current, StringComparer.Ordinal);

        foreach (string key in remove)
        {
            _ = utm.Remove(key.Trim());
        }

        foreach (KeyValuePair<string, string> pair in set)
        {
            utm[pair.Key] = pair.Value;
        }

        return utm;
    }

    /// <summary>
    /// Merges Open Graph options into the current metadata: <paramref name="clear"/> (<c>--clear-og</c>)
    /// starts from no fields, then every given option sets its field, or removes it when the value is
    /// <c>""</c>.
    /// </summary>
    /// <param name="current">The current metadata, or <see langword="null"/>.</param>
    /// <param name="set">The options.</param>
    /// <param name="clear">Whether to start from no fields.</param>
    /// <returns>
    /// <paramref name="current"/> when nothing is cleared or set; otherwise the new metadata, which
    /// may have every field empty (it is sent as <c>{}</c> and removes the metadata).
    /// </returns>
    public static OgMeta? ApplyOg(OgMeta? current, OgChanges set, bool clear)
    {
        ArgumentNullException.ThrowIfNull(set);

        if (!clear && !set.Any)
        {
            return current;
        }

        OgMeta start = clear ? new OgMeta() : current ?? new OgMeta();
        return start with
        {
            Title = Field(start.Title, set.Title),
            Description = Field(start.Description, set.Description),
            ImageUrl = Field(start.ImageUrl, set.ImageUrl),
            SiteName = Field(start.SiteName, set.SiteName),
            Type = Field(start.Type, set.Type),
            TwitterCard = Field(start.TwitterCard, set.TwitterCard),
        };
    }

    /// <summary>A tag the way the server stores it: trimmed and lower case.</summary>
    /// <param name="tag">The tag as given.</param>
    /// <returns>The normalized tag.</returns>
    public static string NormalizeTag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return tag.Trim().ToLowerInvariant();
    }

    /// <summary>Adds a normalized tag unless it is empty or already there.</summary>
    /// <param name="tags">The list.</param>
    /// <param name="tag">The tag as given.</param>
    private static void AddTag(List<string> tags, string tag)
    {
        string normalized = NormalizeTag(tag);
        if (normalized.Length > 0 && !tags.Contains(normalized, StringComparer.Ordinal))
        {
            tags.Add(normalized);
        }
    }

    /// <summary>Adds the value of a UTM shortcut option.</summary>
    /// <param name="utm">The parameters read so far.</param>
    /// <param name="key">The key the shortcut sets.</param>
    /// <param name="option">The option name, for messages.</param>
    /// <param name="value">The value, or <see langword="null"/> when the option was not given.</param>
    /// <param name="canRemove">Whether the command has <c>--remove-utm</c>.</param>
    /// <exception cref="CliException">The value is empty, or <c>--utm</c> sets the key too.</exception>
    private static void AddShortcut(Dictionary<string, string> utm, string key, string option, string? value, bool canRemove)
    {
        if (value is null)
        {
            return;
        }

        string trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            throw new CliException(
                option + " needs a value. "
                    + (canRemove
                        ? "Remove a UTM parameter with --remove-utm " + key + "."
                        : "Leave the option out to set no " + key + "."),
                ExitCodes.Usage);
        }

        if (!utm.TryAdd(key, trimmed))
        {
            throw new CliException(key + " is set twice: by --utm and by " + option + ".", ExitCodes.Usage);
        }
    }

    /// <summary>One Open Graph field after an option: not given keeps it, <c>""</c> removes it, a value sets it.</summary>
    /// <param name="current">The current value.</param>
    /// <param name="given">The option value, or <see langword="null"/> when not given.</param>
    /// <returns>The new value, or <see langword="null"/> for none.</returns>
    private static string? Field(string? current, string? given)
    {
        if (given is null)
        {
            return current;
        }

        string trimmed = given.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
