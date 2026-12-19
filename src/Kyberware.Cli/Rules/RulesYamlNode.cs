namespace Kyberware.Cli.Rules;

/// <summary>
/// One node of a parsed YAML document with its position, as built by <see cref="RulesYamlTree"/>
/// from the parser's events.
/// </summary>
internal sealed class RulesYamlNode
{
    /// <summary>The items of a node that is not a sequence.</summary>
    private static readonly IReadOnlyList<RulesYamlNode> NoItems = [];

    /// <summary>The entries of a node that is not a mapping.</summary>
    private static readonly IReadOnlyList<(RulesYamlNode Key, RulesYamlNode Value)> NoEntries = [];

    /// <summary>Creates a node.</summary>
    /// <param name="kind">The kind of node.</param>
    /// <param name="line">The 1-based line where the node starts, or 0 when unknown.</param>
    /// <param name="column">The 1-based column where the node starts, or 0 when unknown.</param>
    /// <param name="value">The text of a scalar.</param>
    /// <param name="isPlain">Whether a scalar is plain, that is neither quoted nor a block scalar.</param>
    /// <param name="tag">The core tag of the node without its prefix (<c>str</c>, <c>null</c>, …), or <see langword="null"/>.</param>
    /// <param name="items">The items of a sequence.</param>
    /// <param name="entries">The entries of a mapping.</param>
    private RulesYamlNode(
        RulesYamlNodeKind kind,
        int line,
        int column,
        string? value,
        bool isPlain,
        string? tag,
        IReadOnlyList<RulesYamlNode> items,
        IReadOnlyList<(RulesYamlNode Key, RulesYamlNode Value)> entries)
    {
        Kind = kind;
        Line = line;
        Column = column;
        Value = value;
        IsPlain = isPlain;
        Tag = tag;
        Items = items;
        Entries = entries;
    }

    /// <summary>The kind of node.</summary>
    public RulesYamlNodeKind Kind { get; }

    /// <summary>The 1-based line where the node starts, or 0 when unknown.</summary>
    public int Line { get; }

    /// <summary>The 1-based column where the node starts, or 0 when unknown.</summary>
    public int Column { get; }

    /// <summary>The text of a scalar as YAML reads it (quotes and escapes resolved); <see langword="null"/> for other kinds.</summary>
    public string? Value { get; }

    /// <summary>Whether a scalar is plain: written without quotes and not as a literal or folded block.</summary>
    public bool IsPlain { get; }

    /// <summary>
    /// The core tag of the node without its prefix (<c>str</c>, <c>int</c>, <c>bool</c>, <c>null</c>,
    /// <c>seq</c>, <c>map</c>), or <see langword="null"/>.
    /// </summary>
    public string? Tag { get; }

    /// <summary>The items of a sequence; empty for other kinds.</summary>
    public IReadOnlyList<RulesYamlNode> Items { get; }

    /// <summary>The entries of a mapping in document order; empty for other kinds.</summary>
    public IReadOnlyList<(RulesYamlNode Key, RulesYamlNode Value)> Entries { get; }

    /// <summary>
    /// Whether the node is a null scalar: tagged <c>!!null</c>, or plain and empty, <c>~</c>,
    /// <c>null</c>, <c>Null</c> or <c>NULL</c> (and not tagged <c>!!str</c>).
    /// </summary>
    public bool IsNull => Kind == RulesYamlNodeKind.Scalar
        && (string.Equals(Tag, "null", StringComparison.Ordinal)
            || (!string.Equals(Tag, "str", StringComparison.Ordinal)
                && IsPlain
                && Value is "" or "~" or "null" or "Null" or "NULL"));

    /// <summary>Creates a scalar node.</summary>
    /// <param name="value">The text.</param>
    /// <param name="isPlain">Whether the scalar is plain.</param>
    /// <param name="tag">The core tag without its prefix, or <see langword="null"/>.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    /// <returns>The node.</returns>
    public static RulesYamlNode ForScalar(string value, bool isPlain, string? tag, int line, int column) =>
        new(RulesYamlNodeKind.Scalar, line, column, value, isPlain, tag, NoItems, NoEntries);

    /// <summary>Creates a sequence node.</summary>
    /// <param name="items">The items.</param>
    /// <param name="tag">The core tag without its prefix, or <see langword="null"/>.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    /// <returns>The node.</returns>
    public static RulesYamlNode ForSequence(IReadOnlyList<RulesYamlNode> items, string? tag, int line, int column) =>
        new(RulesYamlNodeKind.Sequence, line, column, null, false, tag, items, NoEntries);

    /// <summary>Creates a mapping node.</summary>
    /// <param name="entries">The entries in document order.</param>
    /// <param name="tag">The core tag without its prefix, or <see langword="null"/>.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    /// <returns>The node.</returns>
    public static RulesYamlNode ForMapping(
        IReadOnlyList<(RulesYamlNode Key, RulesYamlNode Value)> entries, string? tag, int line, int column) =>
        new(RulesYamlNodeKind.Mapping, line, column, null, false, tag, NoItems, entries);
}
