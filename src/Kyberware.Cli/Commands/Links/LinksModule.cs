using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// <c>kyberware links</c>: short links, their routing rules and the templates that prefill them.
/// </summary>
/// <remarks>
/// The command groups are added by partial methods that live in files of their own
/// (<c>LinksModule.Links.cs</c>, <c>LinksModule.Tools.cs</c>, <c>LinksModule.Rules.cs</c>,
/// <c>LinksModule.Templates.cs</c>), so each part of the tree is wired without editing this file.
/// They are called in help order: list, get, create, edit, archive, delete, versions; import, qr,
/// test; rules; templates. A part that is not implemented adds nothing.
/// </remarks>
internal sealed partial class LinksModule : ICommandModule
{
    /// <summary>The description of <c>kyberware links</c> in help.</summary>
    internal const string Description = "Create, change and test short links and their routing rules.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command links = new("links", Description);
        AddLinkCommands(links, services);
        AddToolCommands(links, services);
        AddRuleCommands(links, services);
        AddTemplateCommands(links, services);
        root.Subcommands.Add(links);
    }

    /// <summary>
    /// Adds <c>list</c>, <c>get</c>, <c>create</c>, <c>edit</c>, <c>archive</c>, <c>delete</c> and
    /// <c>versions</c>, in this order (<c>LinksModule.Links.cs</c>).
    /// </summary>
    /// <param name="links">The <c>links</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddLinkCommands(Command links, CliServices services);

    /// <summary>Adds <c>import</c>, <c>qr</c> and <c>test</c>, in this order (<c>LinksModule.Tools.cs</c>).</summary>
    /// <param name="links">The <c>links</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddToolCommands(Command links, CliServices services);

    /// <summary>Adds the <c>rules</c> command group (<c>LinksModule.Rules.cs</c>).</summary>
    /// <param name="links">The <c>links</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddRuleCommands(Command links, CliServices services);

    /// <summary>Adds the <c>templates</c> command group (<c>LinksModule.Templates.cs</c>).</summary>
    /// <param name="links">The <c>links</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddTemplateCommands(Command links, CliServices services);
}
