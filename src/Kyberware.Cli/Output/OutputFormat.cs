namespace Kyberware.Cli.Output;

/// <summary>
/// How a command presents its result on standard output, chosen with <c>--output</c> (or
/// <c>--json</c>).
/// </summary>
/// <remarks>
/// <see cref="Table"/> is for people. The other three are for scripts: their standard output carries
/// only the data, and every status line goes to standard error instead.
/// </remarks>
internal enum OutputFormat
{
    /// <summary>Aligned columns and label/value blocks for a terminal. The default.</summary>
    Table,

    /// <summary>Indented JSON in the API wire format (snake_case names).</summary>
    Json,

    /// <summary>YAML converted from the same document as <see cref="Json"/>.</summary>
    Yaml,

    /// <summary>RFC 4180 comma-separated values with a header row.</summary>
    Csv,
}
