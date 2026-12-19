namespace Kyberware.Cli.Rules;

/// <summary>
/// Where a <see cref="RuleProblem"/> comes from. Every source except <see cref="Advice"/> blocks
/// saving the rules.
/// </summary>
internal enum RuleProblemSource
{
    /// <summary>The text is not valid YAML, or uses a YAML feature the CLI does not accept.</summary>
    Syntax,

    /// <summary>The YAML is valid but does not have the shape of a rules document.</summary>
    Shape,

    /// <summary>The server's own rule validation, run locally, refuses the rules.</summary>
    Validator,

    /// <summary>A value the server would store but that can never match a client.</summary>
    Lint,

    /// <summary>The server refused the rules when they were sent.</summary>
    Server,

    /// <summary>A hint about a value that works but can surprise; it never blocks saving.</summary>
    Advice,
}
