using System.CommandLine;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// The arguments of the domain commands, each built new per command: the <c>&lt;domain&gt;</c> that
/// names a domain of the workspace, and the <c>&lt;host&gt;</c> that <c>domains add</c> registers.
/// </summary>
internal static class DomainArgument
{
    /// <summary>The description of every <c>&lt;domain&gt;</c> argument.</summary>
    public const string Description = "The domain: its host (go.example.com) or id.";

    /// <summary>The description of the <c>&lt;host&gt;</c> argument of <c>domains add</c>.</summary>
    public const string HostDescription = "The host to serve short links from, for example go.example.com.";

    /// <summary>The <c>&lt;domain&gt;</c> argument.</summary>
    /// <returns>The argument; its value is the host or id as typed.</returns>
    public static Argument<string?> Create() =>
        new("domain")
        {
            Description = Description,
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary>The <c>&lt;host&gt;</c> argument of <c>domains add</c>.</summary>
    /// <returns>The argument; its value is the host as typed.</returns>
    public static Argument<string?> Host() =>
        new("host")
        {
            Description = HostDescription,
            Arity = ArgumentArity.ExactlyOne,
        };
}
