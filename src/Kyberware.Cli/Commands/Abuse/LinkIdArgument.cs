using System.CommandLine;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// The <c>&lt;link-id&gt;</c> argument of <c>kyberware abuse quarantine</c> and <c>release</c>: the numeric link
/// id, the handle the operator routes use across workspaces (<c>AbuseInputs.ParseLinkId</c> reads it).
/// </summary>
internal static class LinkIdArgument
{
    /// <summary>The help text of the argument.</summary>
    public const string ArgumentDescription = "The link id as the abuse queue shows it, for example 7319422148110589953.";

    /// <summary>Creates the <c>&lt;link-id&gt;</c> argument.</summary>
    /// <returns>The argument; exactly one value.</returns>
    public static Argument<string?> Create() =>
        new("link-id")
        {
            Description = ArgumentDescription,
            Arity = ArgumentArity.ExactlyOne,
        };
}
