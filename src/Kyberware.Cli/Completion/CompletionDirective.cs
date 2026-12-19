using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Completion;

/// <summary>
/// The directive <c>[complete:v1]</c>, which the completion scripts call on every Tab:
/// <c>kyberware '[complete:v1]' '&lt;the command line from the program word up to the cursor&gt;'</c>. It is not a
/// command and not in help.
/// </summary>
/// <remarks>
/// <para>
/// System.CommandLine recognizes a directive only before every other argument, so it is always the first. The value
/// after the colon is the protocol version: a script saved to a file outlives an upgrade, and a mismatch gives no
/// candidates instead of wrong ones. A later protocol adds <c>v2</c> and keeps answering <c>v1</c>.
/// </para>
/// <para>
/// System.CommandLine's own <c>[suggest]</c> directive stays as it is; it matches substrings, lists every alias, offers
/// <c>True</c> and <c>False</c> after flags and prints no descriptions, so the scripts do not use it.
/// </para>
/// </remarks>
internal sealed class CompletionDirective : Directive
{
    /// <summary>The name of the directive.</summary>
    public const string DirectiveName = "complete";

    /// <summary>The protocol version the scripts of this release speak.</summary>
    public const string ProtocolVersion = "v1";

    /// <summary>The directive as the scripts pass it, which each script holds exactly once.</summary>
    public const string Token = "[" + DirectiveName + ":" + ProtocolVersion + "]";

    /// <summary>Creates the directive without its action.</summary>
    private CompletionDirective()
        : base(DirectiveName)
    {
    }

    /// <summary>Creates the directive with its action.</summary>
    /// <param name="services">The services the action runs with.</param>
    /// <returns>The directive.</returns>
    /// <remarks>The action is set here, not in the constructor, because <see cref="Directive.Action"/> is virtual.</remarks>
    public static CompletionDirective Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        CompletionDirective directive = new();
        directive.Action = new CompletionDirectiveAction(directive, services);
        return directive;
    }
}
