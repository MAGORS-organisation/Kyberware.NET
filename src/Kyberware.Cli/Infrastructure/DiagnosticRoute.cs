namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Where the diagnostics of the API clients go while a panel owns the terminal
/// (<see cref="CliContext.RouteDiagnostics"/>): their <c>--verbose</c> lines and their notices, the token source's
/// lines included.
/// </summary>
/// <param name="Verbose">Receives the <c>--verbose</c> lines, only while <c>--verbose</c> is given.</param>
/// <param name="Notice">Receives the notices, such as the announcement of a long wait or a renewal note.</param>
/// <remarks>Both are called from the threads of background requests, so they must be thread-safe.</remarks>
internal sealed record DiagnosticRoute(Action<string> Verbose, Action<string> Notice);
