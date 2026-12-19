namespace Kyberware.Cli.Rules;

/// <summary>The three kinds of YAML node.</summary>
internal enum RulesYamlNodeKind
{
    /// <summary>A single value: plain, quoted, literal or folded text.</summary>
    Scalar,

    /// <summary>A list.</summary>
    Sequence,

    /// <summary>A mapping of keys to values.</summary>
    Mapping,
}
