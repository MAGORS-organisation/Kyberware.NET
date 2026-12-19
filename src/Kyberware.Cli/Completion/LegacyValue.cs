namespace Kyberware.Cli.Completion;

/// <summary>The closed set of values of one option or argument of parts 4 to 6, which completion offers.</summary>
/// <param name="CommandPath">The command below the root, for example <c>["links", "qr"]</c>; empty for a global option.</param>
/// <param name="SymbolName">The option name, for example <c>--ecc</c>, or the argument name, for example <c>platform</c>.</param>
/// <param name="IsArgument">Whether the symbol is an argument rather than an option.</param>
/// <param name="Replace">
/// Whether the values replace the sources the symbol already has (<c>--output</c>, whose enum source offers
/// <c>Table</c>, <c>Json</c>, <c>Yaml</c> and <c>Csv</c>); otherwise they are added only to a symbol without sources.
/// </param>
/// <param name="Values">The values in the order completion offers them, each with its menu text or <see langword="null"/>.</param>
internal sealed record LegacyValue(
    IReadOnlyList<string> CommandPath,
    string SymbolName,
    bool IsArgument,
    bool Replace,
    IReadOnlyList<(string Value, string? Description)> Values);
