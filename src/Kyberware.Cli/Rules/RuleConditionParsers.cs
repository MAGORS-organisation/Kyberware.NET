using System.Globalization;
using Kyberware.Domain.Primitives;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Reads the condition and action options of <c>links rules add</c> (§1.15, §3.4). Every option may be
/// given several times and each value may hold a comma list; entries are trimmed and empty entries
/// dropped. A value that cannot be read is a usage error (<see cref="ExitCodes.Usage"/>) that says
/// what the option takes.
/// </summary>
internal static class RuleConditionParsers
{
    /// <summary>The longest generated rule id before a <c>-2</c>, <c>-3</c>, … suffix.</summary>
    public const int MaxGeneratedIdLength = 40;

    /// <summary>The id generated for a condition that names no platform, country, language or channel.</summary>
    public const string FallbackId = "rule";

    /// <summary>The message for an unreadable <c>--hours</c>.</summary>
    private const string HoursMessage = "--hours takes UTC hours from 0 to 23, for example 9-17 or 8,12,18.";

    /// <summary>The message for an unreadable <c>--days</c>.</summary>
    private const string DaysMessage = "--days takes days such as mon-fri or sat,sun (or 0-6, where 0 is Sunday).";

    /// <summary>The message for an unreadable <c>--ab</c>.</summary>
    private const string AbMessage = "--ab needs variant=percent, for example --ab B=30.";

    /// <summary>The message for an unreadable <c>--then</c>.</summary>
    private const string ActionMessage = "--then must be web, app-or-store, store-only, app-only or block.";

    /// <summary>The message for an unreadable <c>--interstitial</c>.</summary>
    private const string InterstitialMessage = "--interstitial must be auto, always or never.";

    /// <summary>The message for an unreadable <c>--platform</c>.</summary>
    private const string PlatformMessage = "--platform must be ios, android, desktop, other or unknown.";

    /// <summary>The message for an unreadable <c>--country</c>.</summary>
    private const string CountryMessage = "--country takes two-letter country codes such as SK or SK,CZ.";

    /// <summary>The message for an unreadable <c>--language</c>.</summary>
    private const string LanguageMessage = "--language takes language codes such as en or sk.";

    /// <summary>The message for an unreadable <c>--region</c>.</summary>
    private const string RegionMessage = "--region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI.";

    /// <summary>The days of the week by name, 0 = Sunday.</summary>
    private static readonly string[] DayNames = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    /// <summary>The days of the week by full name, 0 = Sunday.</summary>
    private static readonly string[] FullDayNames = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];

    /// <summary>
    /// Reads version bounds (<c>--os-version</c>, <c>--app-version</c>): <c>=v</c>, <c>&gt;v</c>,
    /// <c>&gt;=v</c>, <c>&lt;v</c>, <c>&lt;=v</c>, and a bare <c>v</c> for <c>=v</c>, for example
    /// <c>&gt;=17,&lt;18.2</c>.
    /// </summary>
    /// <param name="optionName">The option, with or without its leading dashes, for the message.</param>
    /// <param name="values">The option's values.</param>
    /// <returns>The predicate; each bound at most once, each a version that <see cref="VersionComparer"/> can read.</returns>
    /// <exception cref="CliException"><c>--&lt;option&gt; takes bounds such as &gt;=17 or &gt;=17,&lt;18.2.</c></exception>
    public static VersionPredicate ParseBounds(string optionName, IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(optionName);
        ArgumentNullException.ThrowIfNull(values);

        string option = optionName.StartsWith("--", StringComparison.Ordinal) ? optionName : "--" + optionName;
        string message = option + " takes bounds such as >=17 or >=17,<18.2.";
        string? eq = null;
        string? gt = null;
        string? gte = null;
        string? lt = null;
        string? lte = null;
        bool any = false;
        foreach (string entry in Split(values))
        {
            (string symbol, string version) = SplitBound(entry);
            version = version.Trim();
            if (version.Length == 0 || !VersionComparer.TryNormalize(version, out _))
            {
                throw Usage(message);
            }

            ref string? bound = ref eq;
            switch (symbol)
            {
                case ">":
                    bound = ref gt;
                    break;
                case ">=":
                    bound = ref gte;
                    break;
                case "<":
                    bound = ref lt;
                    break;
                case "<=":
                    bound = ref lte;
                    break;
            }

            if (bound is not null)
            {
                throw Usage(message);
            }

            bound = version;
            any = true;
        }

        if (!any)
        {
            throw Usage(message);
        }

        return new VersionPredicate { Eq = eq, Gt = gt, Gte = gte, Lt = lt, Lte = lte };
    }

    /// <summary>Reads <c>--hours</c>: hours <c>h</c> or inclusive ranges <c>a-b</c> from 0 to 23.</summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The hours, sorted and without repeats.</returns>
    /// <exception cref="CliException">When a value is not an hour or a range of hours.</exception>
    public static int[] ParseHours(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return ParseRanges(values, 23, static text => TryNumber(text, out int hour) ? hour : (int?)null, HoursMessage);
    }

    /// <summary>
    /// Reads <c>--days</c>: <c>sun</c> … <c>sat</c> (any case; full names too) or 0 to 6 with 0 for
    /// Sunday, and inclusive ranges such as <c>mon-fri</c>.
    /// </summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The days, 0 = Sunday, sorted and without repeats.</returns>
    /// <exception cref="CliException">When a value is not a day or a range of days.</exception>
    public static int[] ParseDays(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return ParseRanges(values, 6, Day, DaysMessage);
    }

    /// <summary>Reads <c>--ab</c>: <c>variant=percent</c>, for example <c>B=30</c> (a trailing <c>%</c> is accepted).</summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The variants in the order given; the server's rules for names and percentages are checked later.</returns>
    /// <exception cref="CliException">When a value is not <c>variant=percent</c>.</exception>
    public static AbVariant[] ParseAb(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        List<AbVariant> variants = [];
        foreach (string entry in Split(values))
        {
            int equals = entry.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw Usage(AbMessage);
            }

            string name = entry[..equals].Trim();
            string percentText = entry[(equals + 1)..].Trim();
            if (percentText.EndsWith('%', StringComparison.Ordinal))
            {
                percentText = percentText[..^1].TrimEnd();
            }

            if (name.Length == 0 || !TryNumber(percentText, out int percent))
            {
                throw Usage(AbMessage);
            }

            variants.Add(new AbVariant { Variant = name, Percent = percent });
        }

        if (variants.Count == 0)
        {
            throw Usage(AbMessage);
        }

        return [.. variants];
    }

    /// <summary>
    /// Reads <c>--then</c>: <c>web</c>, <c>app-or-store</c>, <c>store-only</c>, <c>app-only</c> or
    /// <c>block</c>, in any case, with <c>_</c> accepted for <c>-</c>.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The action.</returns>
    /// <exception cref="CliException">When the value is none of them.</exception>
    public static RoutingActionKind ParseAction(string value) =>
        Normalize(value) switch
        {
            "web" => RoutingActionKind.Web,
            "app-or-store" => RoutingActionKind.AppOrStore,
            "store-only" => RoutingActionKind.StoreOnly,
            "app-only" => RoutingActionKind.AppOnly,
            "block" => RoutingActionKind.Block,
            _ => throw Usage(ActionMessage),
        };

    /// <summary>Reads <c>--interstitial</c>: <c>auto</c>, <c>always</c> or <c>never</c>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The mode.</returns>
    /// <exception cref="CliException">When the value is none of them.</exception>
    public static InterstitialMode ParseInterstitial(string value) =>
        Normalize(value) switch
        {
            "auto" => InterstitialMode.Auto,
            "always" => InterstitialMode.Always,
            "never" => InterstitialMode.Never,
            _ => throw Usage(InterstitialMessage),
        };

    /// <summary>
    /// Generates an id for a new rule: its platform, country, language and channel values, in this
    /// order, in lower case with <c>_</c> written as <c>-</c>, joined with <c>-</c> and cut to
    /// <see cref="MaxGeneratedIdLength"/> characters (<see cref="FallbackId"/> when there are none);
    /// <c>-2</c>, <c>-3</c>, … is added until the id is not used yet.
    /// </summary>
    /// <param name="when">The new rule's condition.</param>
    /// <param name="existing">The link's rules.</param>
    /// <returns>The id, for example <c>android-sk-cz</c>.</returns>
    public static string GenerateId(RuleCondition when, IReadOnlyList<RoutingRule> existing)
    {
        ArgumentNullException.ThrowIfNull(when);
        ArgumentNullException.ThrowIfNull(existing);

        List<string> parts = [];
        AddIdParts(parts, when.Platform);
        AddIdParts(parts, when.Country);
        AddIdParts(parts, when.Language);
        AddIdParts(parts, when.Channel);

        string id = string.Join('-', parts);
        if (id.Length > MaxGeneratedIdLength)
        {
            id = id[..MaxGeneratedIdLength].TrimEnd('-');
        }

        if (id.Length == 0)
        {
            id = FallbackId;
        }

        HashSet<string> used = new(existing.Select(rule => rule.Id ?? string.Empty), StringComparer.Ordinal);
        if (!used.Contains(id))
        {
            return id;
        }

        for (int suffix = 2; ; suffix++)
        {
            string candidate = string.Create(CultureInfo.InvariantCulture, $"{id}-{suffix}");
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>Reads <c>--platform</c>.</summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The platform names in lower case, without repeats.</returns>
    /// <exception cref="CliException"><c>--platform must be ios, android, desktop, other or unknown.</c></exception>
    public static string[] ParsePlatforms(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return ParseNames(values, ClientVocabulary.PlatformName, PlatformMessage);
    }

    /// <summary>Reads <c>--channel</c>.</summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The channel names, without repeats.</returns>
    /// <exception cref="CliException"><c>--channel must be one of: &lt;list&gt;.</c></exception>
    public static string[] ParseChannels(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return ParseNames(values, ClientVocabulary.ChannelName, "--channel must be one of: " + ClientVocabulary.ChannelList + ".");
    }

    /// <summary>Reads <c>--country</c>: two-letter codes, written in upper case.</summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The country codes in upper case, without repeats.</returns>
    /// <exception cref="CliException">
    /// <c>--country takes two-letter country codes such as SK or SK,CZ.</c>, with <c> Use CZ.</c> for a
    /// known alpha-3 code such as <c>CZE</c>.
    /// </exception>
    public static string[] ParseCountries(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        List<string> countries = [];
        foreach (string entry in Split(values))
        {
            if (entry.Length != 2 || !char.IsAsciiLetter(entry[0]) || !char.IsAsciiLetter(entry[1]))
            {
                throw Usage(CountryCodes.FromAlpha3(entry) is { } alpha2 ? CountryMessage + " Use " + alpha2 + "." : CountryMessage);
            }

            AddDistinct(countries, entry.ToUpperInvariant());
        }

        return NotEmpty(countries, CountryMessage);
    }

    /// <summary>
    /// Reads <c>--language</c>. Only the primary subtag counts when the server compares languages,
    /// so <c>sk-SK</c> is stored as <c>sk</c>.
    /// </summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The primary language subtags in lower case, without repeats.</returns>
    /// <exception cref="CliException"><c>--language takes language codes such as en or sk.</c></exception>
    public static string[] ParseLanguages(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        List<string> languages = [];
        foreach (string entry in Split(values))
        {
            string primary = RulesValidator.PrimarySubtag(entry) ?? throw Usage(LanguageMessage);
            AddDistinct(languages, primary);
        }

        return NotEmpty(languages, LanguageMessage);
    }

    /// <summary>Reads <c>--region</c>: ISO 3166-2 subdivision codes without the country, written in upper case.</summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The region codes in upper case, without repeats.</returns>
    /// <exception cref="CliException">
    /// <c>--region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI.</c>,
    /// with <c> Use BL.</c> when a full <c>SK-BL</c> code was given.
    /// </exception>
    public static string[] ParseRegions(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        List<string> regions = [];
        foreach (string entry in Split(values))
        {
            if (!IsRegionCode(entry))
            {
                throw Usage(SubdivisionFromIso31662(entry) is { } sub ? RegionMessage + " Use " + sub + "." : RegionMessage);
            }

            AddDistinct(regions, entry.ToUpperInvariant());
        }

        return NotEmpty(regions, RegionMessage);
    }

    /// <summary>Whether a value is an ISO 3166-2 subdivision code: one to three ASCII letters or digits.</summary>
    internal static bool IsRegionCode(string value)
    {
        if (value.Length is < 1 or > 3)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Extracts the uppercase subdivision part when <paramref name="value"/> has the <c>CC-SUB</c> shape.</summary>
    internal static string? SubdivisionFromIso31662(string value)
    {
        if (value.Length < 4 || value[2] != '-' || !char.IsAsciiLetter(value[0]) || !char.IsAsciiLetter(value[1]))
        {
            return null;
        }

        string sub = value[3..];
        return IsRegionCode(sub) ? sub.ToUpperInvariant() : null;
    }

    /// <summary>Splits option values on commas, trims the entries and drops empty ones.</summary>
    /// <param name="values">The option's values.</param>
    /// <returns>The entries.</returns>
    private static List<string> Split(IEnumerable<string?> values)
    {
        List<string> entries = [];
        foreach (string? value in values)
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

    /// <summary>Splits a bound into its operator and version; a bare version means <c>=</c>.</summary>
    /// <param name="entry">The bound, for example <c>&gt;=17</c>.</param>
    /// <returns>The operator (<c>=</c>, <c>&gt;</c>, <c>&gt;=</c>, <c>&lt;</c> or <c>&lt;=</c>) and the rest.</returns>
    private static (string Symbol, string Version) SplitBound(string entry)
    {
        if (entry.StartsWith(">=", StringComparison.Ordinal) || entry.StartsWith("<=", StringComparison.Ordinal))
        {
            return (entry[..2], entry[2..]);
        }

        if (entry.StartsWith('>', StringComparison.Ordinal)
            || entry.StartsWith('<', StringComparison.Ordinal)
            || entry.StartsWith('=', StringComparison.Ordinal))
        {
            return (entry[..1], entry[1..]);
        }

        return ("=", entry);
    }

    /// <summary>Reads items and inclusive ranges of whole numbers from 0 to a maximum.</summary>
    /// <param name="values">The option's values.</param>
    /// <param name="max">The largest number allowed.</param>
    /// <param name="read">Reads one end of a range, or returns <see langword="null"/>.</param>
    /// <param name="message">The message for a value that cannot be read.</param>
    /// <returns>The numbers, sorted and without repeats.</returns>
    private static int[] ParseRanges(IEnumerable<string> values, int max, Func<string, int?> read, string message)
    {
        SortedSet<int> numbers = new();
        foreach (string entry in Split(values))
        {
            int dash = entry.IndexOf('-', StringComparison.Ordinal);
            int? first = read(dash < 0 ? entry : entry[..dash].Trim());
            int? last = dash < 0 ? first : read(entry[(dash + 1)..].Trim());
            if (first is not int start || last is not int end || start < 0 || end > max || start > end)
            {
                throw Usage(message);
            }

            for (int number = start; number <= end; number++)
            {
                numbers.Add(number);
            }
        }

        if (numbers.Count == 0)
        {
            throw Usage(message);
        }

        return [.. numbers];
    }

    /// <summary>Reads a day: a short or full English name, or 0 to 6.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The day, 0 = Sunday, or <see langword="null"/>.</returns>
    private static int? Day(string text)
    {
        if (TryNumber(text, out int number))
        {
            return number;
        }

        string name = text.ToLowerInvariant();
        int index = Array.IndexOf(DayNames, name);
        if (index < 0)
        {
            index = Array.IndexOf(FullDayNames, name);
        }

        return index < 0 ? null : (int?)index;
    }

    /// <summary>Reads a whole number of ASCII digits without a sign.</summary>
    /// <param name="text">The text.</param>
    /// <param name="number">The number.</param>
    /// <returns><see langword="true"/> for a number.</returns>
    private static bool TryNumber(string text, out int number) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);

    /// <summary>Reads names from a vocabulary.</summary>
    /// <param name="values">The option's values.</param>
    /// <param name="canonical">Returns the canonical name, or <see langword="null"/> for an unknown value.</param>
    /// <param name="message">The message for an unknown value.</param>
    /// <returns>The canonical names, without repeats.</returns>
    private static string[] ParseNames(IEnumerable<string> values, Func<string, string?> canonical, string message)
    {
        List<string> names = [];
        foreach (string entry in Split(values))
        {
            AddDistinct(names, canonical(entry) ?? throw Usage(message));
        }

        return NotEmpty(names, message);
    }

    /// <summary>Adds the id parts of one condition list.</summary>
    /// <param name="parts">The parts so far.</param>
    /// <param name="values">The list, or <see langword="null"/>.</param>
    private static void AddIdParts(List<string> parts, string[]? values)
    {
        if (values is null)
        {
            return;
        }

        foreach (string value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                parts.Add(value.Trim().ToLowerInvariant().Replace('_', '-'));
            }
        }
    }

    /// <summary>Adds a value unless it is already listed (ordinal).</summary>
    /// <param name="list">The list.</param>
    /// <param name="value">The value.</param>
    private static void AddDistinct(List<string> list, string value)
    {
        if (!list.Contains(value, StringComparer.Ordinal))
        {
            list.Add(value);
        }
    }

    /// <summary>Returns the values, refusing an option that held no value at all.</summary>
    /// <param name="values">The values.</param>
    /// <param name="message">The message for no value.</param>
    /// <returns>The values as an array.</returns>
    private static string[] NotEmpty(List<string> values, string message)
    {
        if (values.Count == 0)
        {
            throw Usage(message);
        }

        return [.. values];
    }

    /// <summary>Normalizes an option value: trimmed, lower case, <c>_</c> written as <c>-</c>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The normalized value.</returns>
    private static string Normalize(string value) =>
        (value ?? string.Empty).Trim().ToLowerInvariant().Replace('_', '-');

    /// <summary>Creates the usage error for an option value.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The exception.</returns>
    private static CliException Usage(string message) => new(message, ExitCodes.Usage);
}
