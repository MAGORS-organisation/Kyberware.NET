namespace Kyberware.Cli.Rules;

/// <summary>
/// Where the parts of a rules document are in its text: validator-style paths such as
/// <c>rules[0].then.url</c> mapped to 1-based line and column.
/// </summary>
/// <remarks>
/// A field is recorded at its key, a list item at the item itself, and <c>rules</c> at the
/// <c>rules:</c> key (or at the root of a bare list). A path that was not recorded resolves to its
/// nearest recorded ancestor, so a server error about <c>rules[1].when.ab[0].percent</c> still finds
/// the rule when only <c>rules[1]</c> is known.
/// </remarks>
internal sealed class RulesSourceMap
{
    /// <summary>The recorded positions by path.</summary>
    private readonly Dictionary<string, (int Line, int Column)> _positions;

    /// <summary>Creates a map from recorded positions.</summary>
    /// <param name="positions">The positions by validator-style path.</param>
    public RulesSourceMap(IReadOnlyDictionary<string, (int Line, int Column)> positions)
    {
        ArgumentNullException.ThrowIfNull(positions);
        _positions = new Dictionary<string, (int Line, int Column)>(positions, StringComparer.Ordinal);
    }

    /// <summary>A map that knows no position, for rules that did not come from a file.</summary>
    public static RulesSourceMap Empty { get; } = new(new Dictionary<string, (int Line, int Column)>(StringComparer.Ordinal));

    /// <summary>Finds the position of a path, or of its nearest recorded ancestor.</summary>
    /// <param name="path">A validator-style path, for example <c>rules[0].when.country[1]</c>.</param>
    /// <returns>The 1-based line and column, or <see langword="null"/> when neither the path nor an ancestor is known.</returns>
    public (int Line, int Column)? Find(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        string? current = path;
        while (current is not null)
        {
            if (_positions.TryGetValue(current, out (int Line, int Column) position))
            {
                return position;
            }

            current = Parent(current);
        }

        return null;
    }

    /// <summary>The path one level up: <c>a.b[2]</c> → <c>a.b</c> → <c>a</c>.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The parent path, or <see langword="null"/> at the top.</returns>
    private static string? Parent(string path)
    {
        if (path.Length == 0)
        {
            return null;
        }

        int cut = path[^1] == ']' ? path.LastIndexOf('[', StringComparison.Ordinal) : path.LastIndexOf('.', StringComparison.Ordinal);
        return cut > 0 ? path[..cut] : null;
    }
}
