namespace Kyberware.Cli.Infrastructure;

/// <summary>The process <see cref="SystemBrowserLauncher"/> starts to open an address in a browser.</summary>
/// <param name="FileName">The program, or the address itself when <paramref name="UseShellExecute"/> is set.</param>
/// <param name="Arguments">The arguments, each passed to the program as one argument.</param>
/// <param name="UseShellExecute">Whether the operating system opens <paramref name="FileName"/> with its handler.</param>
internal sealed record BrowserCommand(string FileName, IReadOnlyList<string> Arguments, bool UseShellExecute);
