namespace Kyberware.Cli.Completion;

/// <summary>One value the completion offers, with the text a shell's menu shows next to it.</summary>
/// <param name="Value">
/// The value, a safe command name, option name or value (<see cref="CompletionProtocol"/>), so no shell has to quote it.
/// </param>
/// <param name="Description">The menu text, ASCII, at most 80 characters; <see langword="null"/> for none.</param>
internal sealed record CompletionCandidate(string Value, string? Description);
