using System.CommandLine;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Commands;

/// <summary>
/// <c>kyberware profile list</c>, <c>use</c> and <c>remove</c>: the named server profiles in
/// <c>config.json</c>.
/// </summary>
internal sealed class ProfileCommands : ICommandModule
{
    /// <summary>The description of <c>kyberware profile remove</c>.</summary>
    internal const string RemoveDescription = "Remove a profile and its stored API key or sign-in. Asks first unless --yes is given.";

    /// <summary>The <c>Sign-in</c> column of a profile that signs in with single sign-on and is signed in.</summary>
    internal const string SingleSignOnText = "single sign-on";

    /// <summary>The <c>Sign-in</c> column of a profile without a recorded credential.</summary>
    internal const string SignedOutText = "signed out";

    /// <summary>The <c>Sign-in</c> column of a profile with a recorded API key.</summary>
    internal const string ApiKeyText = "API key";

    /// <summary>The columns of <c>kyberware profile list</c> in the table and CSV formats.</summary>
    private static readonly Column<ProfileSummary>[] ListColumns =
    [
        new("Current", profile => profile.Current ? "*" : string.Empty),
        new("Name", profile => profile.Name),
        new("Server", profile => profile.Server),
        new("Workspace", profile => profile.WorkspaceSlug),
        new(AuthCommands.SignInLabel, DescribeSignIn),
        new("Key prefix", profile => profile.KeyPrefix),
    ];

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command profile = new("profile", "List the saved profiles, choose the current one or remove one.");
        profile.Subcommands.Add(CreateList(services));
        profile.Subcommands.Add(CreateUse(services));
        profile.Subcommands.Add(CreateRemove(services));
        root.Subcommands.Add(profile);
    }

    /// <summary>The failure for a profile name that is not in the configuration.</summary>
    /// <param name="name">A valid profile name.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.NotFound"/>).</returns>
    internal static CliException ProfileNotFound(string name) =>
        new(
            "There is no profile named " + name + ".",
            ExitCodes.NotFound,
            "`kyberware profile list` shows the profiles; `kyberware login --profile " + name + "` creates this one.");

    /// <summary>Builds <c>kyberware profile list</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private static Command CreateList(CliServices services)
    {
        Command list = new("list", "List the saved profiles. The current one is marked with *.");
        list.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => ListAsync(context, token), cancellationToken);
        });
        return list;
    }

    /// <summary>Builds <c>kyberware profile use</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private static Command CreateUse(CliServices services)
    {
        Argument<string> name = new("name") { Description = "The profile to make current." };
        Command use = new("use", "Make a profile the current one, used when --profile and KYBERWARE_PROFILE are not given.");
        use.Arguments.Add(name);
        use.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string? profile = parse.GetValue(name);
            return CommandRunner.RunAsync(context, token => UseAsync(context, profile, token), cancellationToken);
        });
        return use;
    }

    /// <summary>Builds <c>kyberware profile remove</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private static Command CreateRemove(CliServices services)
    {
        Argument<string> name = new("name") { Description = "The profile to remove." };
        Command remove = new("remove", RemoveDescription);
        remove.Arguments.Add(name);
        remove.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string? profile = parse.GetValue(name);
            return CommandRunner.RunAsync(context, token => RemoveAsync(context, profile, token), cancellationToken);
        });
        return remove;
    }

    /// <summary>Lists the profiles.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> ListAsync(CliContext context, CancellationToken cancellationToken)
    {
        CliConfig config = await context.Config.LoadAsync(cancellationToken);
        string? current = CurrentProfile(config);

        ProfileSummary[] profiles = config.Profiles
            .Select(pair => new ProfileSummary
            {
                Name = pair.Key,
                Server = pair.Value.Server,
                WorkspaceSlug = pair.Value.WorkspaceSlug,
                KeyPrefix = pair.Value.KeyPrefix,
                CredentialStore = pair.Value.CredentialStore,
                Current = string.Equals(pair.Key, current, StringComparison.Ordinal),
                SignIn = AuthCommands.IsOidc(pair.Value) ? ProfileSettings.OidcSignIn : ProfileSettings.ApiKeySignIn,
                Account = AuthCommands.IsOidc(pair.Value) ? pair.Value.Oidc?.Account : null,
                SignedIn = AuthCommands.IsOidc(pair.Value)
                    ? !string.IsNullOrEmpty(pair.Value.Oidc?.SessionId)
                    : pair.Value.KeyPrefix is not null,
            })
            .ToArray();

        context.Output.WriteList(profiles, ListColumns, "There are no profiles yet. Sign in with `kyberware login --server <url>`.");
        return ExitCodes.Success;
    }

    /// <summary>Makes a profile the current one.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="name">The profile name from the command line.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> UseAsync(CliContext context, string? name, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValid(name);
        CliConfig config = await context.Config.LoadAsync(cancellationToken);
        if (!config.Profiles.TryGetValue(name, out ProfileSettings? settings))
        {
            throw ProfileNotFound(name);
        }

        config.CurrentProfile = name;
        await context.Config.SaveAsync(config, cancellationToken);
        context.Output.Success("Profile " + name + " is now the current profile (" + settings.Server + ").");

        string? fromEnvironment = context.Environment.Get(CliEnvironment.ProfileVariable);
        if (fromEnvironment is not null && !string.Equals(fromEnvironment, name, StringComparison.Ordinal))
        {
            context.Output.Warning("KYBERWARE_PROFILE is set, so commands keep using the profile it names until it is unset.");
        }

        return ExitCodes.Success;
    }

    /// <summary>Removes a profile and its stored key, after asking unless <c>--yes</c> was given.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="name">The profile name from the command line.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// Only a key the profile can show is its own is removed (see <see cref="AuthCommands.RemoveOwnKeyAsync"/>):
    /// keyring entries are named after the profile alone, so an entry that holds another key, or that
    /// the profile recorded no key for, may belong to another configuration directory. It is left in
    /// place and named, by store and key prefix, after the profile is removed. A profile whose key is
    /// in a keyring this session cannot reach stays, even when a leftover in the fallback file was
    /// cleared: it is what still leads to that key.
    /// </remarks>
    private static async Task<int> RemoveAsync(CliContext context, string? name, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValid(name);
        CliConfig config = await context.Config.LoadAsync(cancellationToken);
        if (!config.Profiles.TryGetValue(name, out ProfileSettings? settings))
        {
            throw ProfileNotFound(name);
        }

        bool singleSignOn = AuthCommands.IsOidc(settings);
        if (!context.AssumeYes)
        {
            if (!context.Environment.IsInteractive)
            {
                throw new CliException(
                    "Removing profile " + name + " needs a confirmation, and there is no terminal to ask in.",
                    ExitCodes.Usage,
                    "Add --yes to remove it without asking.");
            }

            bool confirmed = await context.Prompt.ConfirmAsync(
                "Remove profile " + name + " (" + settings.Server + ") and its stored " + (singleSignOn ? "sign-in?" : "API key?"),
                defaultAnswer: false,
                cancellationToken);
            if (!confirmed)
            {
                context.Output.Info("Profile " + name + " was kept.");
                return ExitCodes.Success;
            }
        }

        if (singleSignOn)
        {
            return await RemoveSignedInAsync(context, config, name, settings, cancellationToken);
        }

        ICredentialStore store = context.CredentialStores(settings.CredentialStore);
        (StoredKeyRemoval outcome, string? storedPrefix) = await AuthCommands.RemoveOwnKeyAsync(store, name, settings, cancellationToken);
        bool removedKey = outcome == StoredKeyRemoval.Removed;
        if (AuthCommands.IsUnreachableKeyring(settings, store))
        {
            // Whatever the fallback file held was a leftover. The profile stays, so it still leads to
            // the key once the keyring is reachable again.
            throw AuthCommands.KeyringUnreachable(name, "kyberware profile remove " + name);
        }

        bool wasCurrent = string.Equals(CurrentProfile(config), name, StringComparison.Ordinal);
        _ = config.Profiles.Remove(name);
        if (string.Equals(config.CurrentProfile, name, StringComparison.Ordinal))
        {
            config.CurrentProfile = null;
        }

        await context.Config.SaveAsync(config, cancellationToken);
        context.Output.Success(removedKey
            ? "Removed profile " + name + " and its key in " + AuthCommands.InSentence(store) + "."
            : "Removed profile " + name + ".");
        if (AuthCommands.EntryLeftInPlace(store, name, outcome, storedPrefix) is { } leftInPlace)
        {
            context.Output.Info(leftInPlace);
        }

        if (wasCurrent)
        {
            WriteNextCurrent(context.Output, config);
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// Removes a profile that signs in with single sign-on: ends its sign-in at the identity provider where it offers
    /// revocation, removes the stored sign-in and the profile, then reports.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="settings">The profile.</param>
    /// <param name="cancellationToken">Cancels the command; Ctrl+C during the revocation only ends the revocation.</param>
    /// <returns>The exit code.</returns>
    /// <exception cref="CliException">
    /// The sign-in is in a keyring this session cannot reach (exit code <see cref="ExitCodes.ServerError"/>); the
    /// profile stays, so it still leads to the sign-in once the keyring is reachable again.
    /// </exception>
    private static async Task<int> RemoveSignedInAsync(
        CliContext context,
        CliConfig config,
        string name,
        ProfileSettings settings,
        CancellationToken cancellationToken)
    {
        OidcSignOutResult result = await OidcSignOut.RunAsync(context, name, settings, "kyberware profile remove " + name, cancellationToken);

        bool wasCurrent = string.Equals(CurrentProfile(config), name, StringComparison.Ordinal);
        _ = config.Profiles.Remove(name);
        if (string.Equals(config.CurrentProfile, name, StringComparison.Ordinal))
        {
            config.CurrentProfile = null;
        }

        // Not cancellable: the sign-in is gone, also after Ctrl+C during its revocation.
        await context.Config.SaveAsync(config, CancellationToken.None);
        if (result.Removal == StoredKeyRemoval.Removed)
        {
            context.Output.Success("Removed profile " + name + " and its sign-in in " + AuthCommands.InSentence(result.Store) + ".");
        }
        else
        {
            context.Output.Success("Removed profile " + name + ".");
            context.Output.Info(result.Removal == StoredKeyRemoval.NotStored
                ? AuthCommands.NoStoredSignIn(name)
                : AuthCommands.SessionLeftInPlace(result.Store, name, result.Removal)!);
        }

        foreach ((bool warning, string text) in OidcSignOut.Notes(result))
        {
            AuthCommands.WriteNote(context.Output, warning, text);
        }

        if (wasCurrent)
        {
            WriteNextCurrent(context.Output, config);
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// Names the profile that is current after the current one was removed: the default profile, when there is one,
    /// takes over; say so rather than claim none is current.
    /// </summary>
    /// <param name="output">The output.</param>
    /// <param name="config">The configuration without the removed profile.</param>
    private static void WriteNextCurrent(IOutputWriter output, CliConfig config)
    {
        string? next = CurrentProfile(config);
        output.Info(
            next is not null ? "Profile " + next + " is the current profile now."
            : config.Profiles.Count > 0 ? "No profile is current now. Choose one with `kyberware profile use <name>`."
            : "No profiles are left. Sign in with `kyberware login --server <url>`.");
    }

    /// <summary>The <c>Sign-in</c> column of <c>kyberware profile list</c>, from <c>config.json</c> alone.</summary>
    /// <param name="profile">The row.</param>
    /// <returns>
    /// <c>single sign-on</c> with the account in parentheses when it is known, for a signed-in single sign-on profile;
    /// <c>API key</c> for a profile with a recorded key; <c>signed out</c> otherwise.
    /// </returns>
    private static string DescribeSignIn(ProfileSummary profile)
    {
        if (!profile.SignedIn)
        {
            return SignedOutText;
        }

        if (!string.Equals(profile.SignIn, ProfileSettings.OidcSignIn, StringComparison.Ordinal))
        {
            return ApiKeyText;
        }

        return string.IsNullOrWhiteSpace(profile.Account) ? SingleSignOnText : SingleSignOnText + " (" + profile.Account + ")";
    }

    /// <summary>The profile commands use when neither <c>--profile</c> nor <c>KYBERWARE_PROFILE</c> is given.</summary>
    /// <param name="config">The configuration.</param>
    /// <returns>The current profile, the default profile when it exists, or <see langword="null"/>.</returns>
    internal static string? CurrentProfile(CliConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (config.CurrentProfile is not null)
        {
            return config.CurrentProfile;
        }

        return config.Profiles.ContainsKey(ProfileNames.Default) ? ProfileNames.Default : null;
    }
}
