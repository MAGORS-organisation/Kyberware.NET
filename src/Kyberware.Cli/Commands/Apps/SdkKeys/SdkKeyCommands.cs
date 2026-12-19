using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Apps.SdkKeys;

/// <summary>
/// <c>kyberware apps sdk-keys</c>: the keys the Kyberware SDK inside an app uses. They reach only the
/// SDK endpoints, never the workspace, so they may ship inside the app.
/// </summary>
internal static class SdkKeyCommands
{
    /// <summary>The help text of the group.</summary>
    public const string Description = "Manage the keys the Kyberware SDK in your app uses.";

    /// <summary>Builds the <c>sdk-keys</c> group with <c>list</c>, <c>create</c> and <c>revoke</c>, in this order.</summary>
    /// <param name="services">The services the commands run with.</param>
    /// <returns>The group.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Command group = new("sdk-keys", Description);
        group.Subcommands.Add(SdkKeyListCommand.Create(services));
        group.Subcommands.Add(SdkKeyCreateCommand.Create(services));
        group.Subcommands.Add(SdkKeyRevokeCommand.Create(services));
        return group;
    }
}
