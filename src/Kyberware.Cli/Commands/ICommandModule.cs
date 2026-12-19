using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands;

/// <summary>
/// One area of the command tree, such as sign-in or profiles. A module adds its commands to the
/// root command; <see cref="CliApplication.CreateRootCommand(CliServices)"/> calls every module.
/// </summary>
internal interface ICommandModule
{
    /// <summary>Adds the module's commands to the root command.</summary>
    /// <param name="root">The root command, which already carries <see cref="CliServices.Options"/>.</param>
    /// <param name="services">The services the commands run with.</param>
    void Register(RootCommand root, CliServices services);
}
