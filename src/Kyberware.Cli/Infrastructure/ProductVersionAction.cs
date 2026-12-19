using System.CommandLine;
using System.CommandLine.Invocation;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The action of <c>--version</c>: writes <see cref="CliApplication.ProductVersion"/> and nothing
/// else, so scripts can compare it. Replaces the default action, which also prints the build
/// metadata (the commit after <c>+</c>).
/// </summary>
internal sealed class ProductVersionAction : SynchronousCommandLineAction
{
    /// <summary>Like help, <c>--version</c> wins over other parse errors on the same command line.</summary>
    public override bool ClearsParseErrors => true;

    /// <summary>Writes the product version on a line of its own.</summary>
    /// <param name="parseResult">The parsed command line.</param>
    /// <returns><see cref="ExitCodes.Success"/>.</returns>
    public override int Invoke(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        parseResult.InvocationConfiguration.Output.WriteLine(CliApplication.ProductVersion);
        return ExitCodes.Success;
    }
}
