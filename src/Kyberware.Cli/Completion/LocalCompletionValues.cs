using System.CommandLine;
using System.CommandLine.Completions;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Completion;

/// <summary>
/// The values completion takes from this computer: the profile names and server addresses saved in
/// <c>config.json</c>. Never the server, never a credential store.
/// </summary>
internal static class LocalCompletionValues
{
    /// <summary>The path of <c>kyberware profile use</c>.</summary>
    private static readonly string[] ProfileUsePath = ["profile", "use"];

    /// <summary>The path of <c>kyberware profile remove</c>.</summary>
    private static readonly string[] ProfileRemovePath = ["profile", "remove"];

    /// <summary>
    /// Attaches the profile names to <c>--profile</c> and to the <c>&lt;name&gt;</c> arguments of <c>profile use</c> and
    /// <c>profile remove</c>, and the server addresses to <c>--server</c>. Each symbol gets its source only when it has
    /// none yet, and a blank help name is pinned first, so help stays as it was and never reads <c>config.json</c>. A
    /// symbol that is not in the tree is skipped.
    /// </summary>
    /// <param name="root">The root command, which already holds every other command.</param>
    /// <param name="services">
    /// The services of the tree: its global options and the environment that names the configuration directory.
    /// </param>
    /// <remarks>One <see cref="LocalProfiles"/> serves the whole tree, so the file is read at most once per command line.</remarks>
    public static void Attach(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        LocalProfiles profiles = new(services.Environment);
        AttachTo(services.Options.Profile, _ => ProfileItems(profiles));
        AttachTo(services.Options.Server, _ => ServerItems(profiles));

        foreach (string[] path in new[] { ProfileUsePath, ProfileRemovePath })
        {
            Command? command = CompletionSymbols.FindCommand(root, path);
            Argument? name = command is null ? null : CompletionSymbols.FindArgument(command, "name");
            if (name is not null && name.CompletionSources.Count == 0)
            {
                CompletionSymbols.PinHelpName(name);
                name.CompletionSources.Add(_ => ProfileItems(profiles));
            }
        }
    }

    /// <summary>
    /// The profile names in ordinal order, each described by its server, and <c>, current</c> for the current profile.
    /// </summary>
    /// <param name="profiles">The saved profiles; read when the items are enumerated.</param>
    /// <returns>The items, for example <c>default</c> with <c>https://kyberware.example.com, current</c>.</returns>
    internal static IEnumerable<CompletionItem> ProfileItems(LocalProfiles profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        foreach (LocalProfile profile in profiles.Read())
        {
            yield return new CompletionItem(profile.Name, detail: profile.Current ? profile.Server + ", current" : profile.Server);
        }
    }

    /// <summary>
    /// The distinct server addresses in the order of the sorted profiles, each described by the profiles that use it:
    /// <c>profile &lt;name&gt;</c> or <c>profiles &lt;name&gt;, &lt;name&gt;</c>.
    /// </summary>
    /// <param name="profiles">The saved profiles; read when the items are enumerated.</param>
    /// <returns>The items.</returns>
    internal static IEnumerable<CompletionItem> ServerItems(LocalProfiles profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        List<string> servers = [];
        Dictionary<string, List<string>> names = new(StringComparer.Ordinal);
        foreach (LocalProfile profile in profiles.Read())
        {
            if (!names.TryGetValue(profile.Server, out List<string>? users))
            {
                users = [];
                names.Add(profile.Server, users);
                servers.Add(profile.Server);
            }

            users.Add(profile.Name);
        }

        foreach (string server in servers)
        {
            List<string> users = names[server];
            string label = users.Count == 1 ? "profile " : "profiles ";
            yield return new CompletionItem(server, detail: label + string.Join(", ", users));
        }
    }

    /// <summary>Attaches a source to an option that has none yet, after pinning a blank help name.</summary>
    /// <param name="option">The option.</param>
    /// <param name="source">The source.</param>
    private static void AttachTo(Option option, Func<CompletionContext, IEnumerable<CompletionItem>> source)
    {
        if (option.CompletionSources.Count == 0)
        {
            CompletionSymbols.PinHelpName(option);
            option.CompletionSources.Add(source);
        }
    }
}
