using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands;

/// <summary>
/// <c>kyberware login</c>, <c>kyberware logout</c> and <c>kyberware whoami</c>: signing in with an API
/// key or with single sign-on, removing the stored key or sign-in and showing who the credential belongs to.
/// </summary>
/// <remarks>
/// <para>
/// The key is read from standard input (<c>--with-token</c>), from <c>KYBERWARE_API_KEY</c> or from a
/// prompt that does not echo, never from a command-line argument: command lines are visible to other
/// processes and kept in shell history. The key is never printed; only its public prefix is.
/// </para>
/// <para>
/// Single sign-on (<c>--sso</c>, <c>--no-browser</c>, <c>--device</c>, <c>--port</c>, <c>--audience</c>, or yes to the question an
/// interactive sign-in asks when the server offers it) runs through <see cref="OidcLogin"/>. Its tokens are never
/// printed either, and never written to <c>config.json</c>.
/// </para>
/// </remarks>
internal sealed class AuthCommands : ICommandModule
{
    /// <summary>The description of <c>kyberware login</c>.</summary>
    internal const string LoginDescription =
        "Sign in to a Kyberware server with an API key or single sign-on. The credential is checked with the server, then stored"
        + " for later commands. Single sign-on works where the server offers it.";

    /// <summary>The description of <c>kyberware logout</c>.</summary>
    internal const string LogoutDescription =
        "Sign out of a profile. Its stored API key or sign-in is removed, and a single sign-on session is ended at the identity"
        + " provider where it allows. The profile keeps its server address.";

    /// <summary>The description of <c>kyberware whoami</c>.</summary>
    internal const string WhoamiDescription = "Show the server, the workspace and the API key or single sign-on account in use.";

    /// <summary>The description of <c>--sso</c>.</summary>
    internal const string SsoDescription =
        "Sign in with single sign-on in your browser instead of with an API key. The server's identity provider handles the sign-in.";

    /// <summary>The description of <c>--no-browser</c>.</summary>
    internal const string NoBrowserDescription =
        "Do not open a browser here; paste the address the browser ends on instead. The CLI prints the sign-in address to open in"
        + " a browser on any computer. For SSH sessions and computers without a browser. Implies --sso.";

    /// <summary>The description of <c>--device</c>.</summary>
    internal const string DeviceDescription =
        "Sign in with a code on another device, where the identity provider allows it. Implies --sso.";

    /// <summary>The description of <c>--port</c>.</summary>
    internal const string PortDescription =
        "Receive the browser's answer on this port of 127.0.0.1. For identity providers that allow only a fixed redirect address."
        + " Default: a free port, or the port of the profile's last sign-in. Implies --sso.";

    /// <summary>The description of <c>--audience</c>.</summary>
    internal const string AudienceDescription =
        "The audience that the server must name for its sign-in tokens. Answers the question about an audience that is not the"
        + " address of the server. Ask the server operator for the value. Implies --sso.";

    /// <summary>The description of <c>--credential-store</c>.</summary>
    internal const string CredentialStoreDescription =
        "Where to keep the API key or sign-in: keyring (the default) or file. The keyring is the operating system's credential store.";

    /// <summary>The question of an interactive sign-in on a server that offers single sign-on.</summary>
    internal const string SsoQuestion = "This server offers single sign-on. Sign in with your browser instead of an API key?";

    /// <summary>The hint for single sign-on without the terminals it needs.</summary>
    internal const string SsoNeedsTerminalHint =
        "Scripts sign in with an API key: set KYBERWARE_API_KEY, or pipe a key to `kyberware login --with-token`.";

    /// <summary>The information after a token session's workspace was refused (403).</summary>
    internal const string NoWorkspaceForSignIn =
        "The server found no active workspace or no role for this sign-in. Your workspace and role come from the identity provider;"
        + " ask its administrator.";

    /// <summary>The CSV label and table label of how a profile signs in.</summary>
    internal const string SignInLabel = "Sign-in";

    /// <summary>The cheapest authenticated request, which also names the key's workspace.</summary>
    internal const string TenantPath = "/api/v1/tenants/me";

    /// <summary>The key list, readable by admin and owner keys only.</summary>
    internal const string ApiKeysPath = "/api/v1/api-keys";

    /// <summary>What <c>whoami</c> shows for information the key may not read.</summary>
    internal const string NotVisible = "not visible to this key";

    /// <summary>What <c>whoami</c> shows for a role or scopes when the key list does not hold the key.</summary>
    internal const string NotListed = "not listed";

    /// <summary>
    /// What an API key with no scopes shows for its scopes, in <c>whoami</c> and the key commands: the
    /// key holds every scope of its role.
    /// </summary>
    internal const string NoScopes = "none: the role alone decides";

    /// <summary>The sentence <c>whoami</c> prints when the key may not read the workspace's key list (403).</summary>
    internal const string RoleNotVisible = "Role and scopes are not visible to this key.";

    /// <summary>The sentence for a key the server refuses at sign-in.</summary>
    internal const string KeyRefused = "The server did not accept this key.";

    /// <summary>The largest standard input <c>--with-token</c> reads, in characters.</summary>
    private const int MaxStandardInput = 4 * CredentialSecrets.MaxLength;

    /// <summary>The byte order mark as a character, which a key file saved by some Windows tools starts with.</summary>
    private const char ByteOrderMark = '﻿';

    /// <summary>How to hand the key over, for hints.</summary>
    private const string KeyInputHint =
        "Pipe the key to `kyberware login --with-token`, set KYBERWARE_API_KEY, or run `kyberware login` in a terminal to be asked for it.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        root.Subcommands.Add(CreateLogin(services));
        root.Subcommands.Add(CreateLogout(services));
        root.Subcommands.Add(CreateWhoami(services));
    }

    /// <summary>
    /// Finds the key with a prefix in the workspace's key list, which only admin and owner keys may
    /// read.
    /// </summary>
    /// <param name="client">The client, signed in with the key.</param>
    /// <param name="prefix">The public prefix of the key.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>
    /// Whether the list was visible, and the key when the list holds it. A 403 or 404 answer counts as
    /// not visible.
    /// </returns>
    internal static async Task<(bool Visible, ApiKeyResponse? Key)> LookUpKeyAsync(
        KyberwareApiClient client,
        string prefix,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(prefix);

        IReadOnlyList<ApiKeyResponse> keys;
        try
        {
            keys = (await client.GetListAsync<ApiKeyResponse>(ApiKeysPath, null, cancellationToken)).Items;
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 403 or 404)
        {
            return (false, null);
        }

        ApiKeyResponse? key = keys.FirstOrDefault(item => string.Equals(item.Prefix, prefix, StringComparison.Ordinal));
        return (true, key);
    }

    /// <summary>Builds <c>kyberware login</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private static Command CreateLogin(CliServices services)
    {
        Option<bool> withToken = new("--with-token")
        {
            Description = "Read the API key from standard input, for example `kyberware login --with-token < key.txt`.",
            Arity = ArgumentArity.Zero,
        };

        Option<bool> sso = new("--sso")
        {
            Description = SsoDescription,
            Arity = ArgumentArity.Zero,
        };

        Option<bool> noBrowser = new("--no-browser")
        {
            Description = NoBrowserDescription,
            Arity = ArgumentArity.Zero,
        };

        Option<bool> device = new("--device")
        {
            Description = DeviceDescription,
            Arity = ArgumentArity.Zero,
        };

        Option<int?> port = new("--port")
        {
            Description = PortDescription,
            HelpName = "port",
        };

        Option<string?> audience = new("--audience")
        {
            Description = AudienceDescription,
            HelpName = "audience",
        };

        Option<string?> credentialStore = new("--credential-store")
        {
            Description = CredentialStoreDescription,
            HelpName = CredentialStoreFactory.KeyringKind + "|" + CredentialStoreFactory.FileKind,
        };
        _ = credentialStore.AcceptOnlyFromAmong(CredentialStoreFactory.KeyringKind, CredentialStoreFactory.FileKind);

        // Catches a key typed as an argument, so it is refused without being echoed in a parse error.
        Argument<string[]> stray = new("value")
        {
            Hidden = true,
            Arity = ArgumentArity.ZeroOrMore,
        };

        Command login = new("login", LoginDescription);
        login.Options.Add(withToken);
        login.Options.Add(sso);
        login.Options.Add(noBrowser);
        login.Options.Add(device);
        login.Options.Add(port);
        login.Options.Add(audience);
        login.Options.Add(credentialStore);
        login.Arguments.Add(stray);
        login.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            LoginChoices choices = new(
                parse.GetValue(withToken),
                parse.GetValue(sso),
                parse.GetValue(noBrowser),
                parse.GetValue(device),
                parse.GetValue(port),
                parse.GetValue(audience)?.Trim(),
                parse.GetValue(credentialStore));
            string[] values = parse.GetValue(stray) ?? [];
            return CommandRunner.RunAsync(context, token => LoginAsync(context, choices, values, token), cancellationToken);
        });
        return login;
    }

    /// <summary>Builds <c>kyberware logout</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private static Command CreateLogout(CliServices services)
    {
        Option<bool> all = new("--all")
        {
            Description = "Sign out of every profile.",
            Arity = ArgumentArity.Zero,
        };

        Command logout = new("logout", LogoutDescription);
        logout.Options.Add(all);
        logout.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            bool everyProfile = parse.GetValue(all);
            return CommandRunner.RunAsync(context, token => LogoutAsync(context, everyProfile, token), cancellationToken);
        });
        return logout;
    }

    /// <summary>Builds <c>kyberware whoami</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private static Command CreateWhoami(CliServices services)
    {
        Command whoami = new("whoami", WhoamiDescription);
        whoami.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => WhoamiAsync(context, token), cancellationToken);
        });
        return whoami;
    }

    /// <summary>
    /// Signs in: checks the options, reads the server, then either signs in with single sign-on
    /// (<see cref="OidcLogin"/>) or reads the key, checks it with the server and stores it.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="choices">The sign-in options of the command line.</param>
    /// <param name="values">The values on the command line that are not options; login takes none.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// <para>
    /// Every check that needs no server or file runs first (exit code <see cref="ExitCodes.Usage"/>). An option of
    /// single sign-on chooses it, also over <c>KYBERWARE_API_KEY</c>. Otherwise an interactive sign-in whose steps
    /// reach a terminal asks the server whether it offers single sign-on (<c>GET /api/v1/auth/config</c>, anonymous)
    /// and, when it does, asks the user. A server that is too old ends the sign-in there; any other failure of that probe
    /// asks for the key as before, without a word.
    /// </para>
    /// <para>
    /// A stored key and the profile in <c>config.json</c> always describe each other: the key is only
    /// ever sent to the server the profile names, and the profile records the key's prefix. So when
    /// <c>config.json</c> cannot be written the store gets back what it held before, as long as the
    /// entry still holds the key this sign-in stored (only a store that held nothing else, for a
    /// profile that already describes the key just stored, keeps that key); a key the profile recorded
    /// for another server is removed only once <c>config.json</c> points the profile at the new server;
    /// and the old store is cleaned up only once the profile names the new one. A clean-up that fails or
    /// is cancelled after <c>config.json</c> was written is a warning with the step to take by hand: the
    /// sign-in itself is complete, and no later command can show the key left behind is the profile's.
    /// </para>
    /// <para>
    /// A key the profile never recorded is never removed by the clean-ups: keyring entries are named
    /// after the profile only, so it may belong to another configuration directory, and the prefix check
    /// never sends it anyway. Signing in to the profile is the one exception: the user asked for this
    /// key under this name, so it replaces such an entry, and a warning names the prefix it replaced
    /// (see <see cref="AnotherKeyHeld"/>).
    /// </para>
    /// </remarks>
    private static async Task<int> LoginAsync(
        CliContext context,
        LoginChoices choices,
        string[] values,
        CancellationToken cancellationToken)
    {
        if (values.Length > 0)
        {
            // Never repeat the value: it may be a key.
            throw values.Any(ApiKeyShape.LooksLikeKey)
                ? new CliException(
                    "`kyberware login` does not take the API key as an argument: other programs can see command lines, and shells keep them in their history.",
                    ExitCodes.Usage,
                    KeyInputHint)
                : new CliException(
                    "`kyberware login` takes no arguments.",
                    ExitCodes.Usage,
                    "Pass the server with --server <url>, for example `kyberware login --server https://go.example.com`.");
        }

        SignInMethod? requested = ChooseSignInMethod(context, choices);
        bool withToken = choices.WithToken;
        string? storeKind = choices.StoreKind;

        CliConfig config = await context.Config.LoadAsync(cancellationToken);
        string name = context.SelectProfileName(config);
        _ = config.Profiles.TryGetValue(name, out ProfileSettings? existing);

        // --profile and KYBERWARE_PROFILE pick a profile for this run only: they never take over the
        // profile that plain commands use, which may be the implicit default profile.
        string? currentBefore = ProfileCommands.CurrentProfile(config);
        bool namedForThisRun = context.ProfileOverride is not null
            || context.Environment.Get(CliEnvironment.ProfileVariable) is not null;

        Uri server = await ResolveLoginServerAsync(context, existing, cancellationToken);
        string address = ServerAddress.Format(server);
        bool firstProfile = config.Profiles.Count == 0;

        OidcLoginRequest SingleSignOn(SignInMethod chosen) =>
            new(name, existing, config, server, address, chosen, choices.Port, choices.Audience, storeKind, currentBefore, namedForThisRun, firstProfile);

        if (requested is { } method)
        {
            WarnUnencrypted(context, server, singleSignOn: true);
            KyberwareApiClient anonymous = context.CreateApiClient(new ResolvedProfile(name, server, null, ResolvedProfile.NoCredential, existing));
            AuthConfigResponse settings = await OidcLogin.ReadConfigAsync(anonymous, cancellationToken);
            return await OidcLogin.RunAsync(context, SingleSignOn(method), settings, cancellationToken);
        }

        if (!withToken
            && context.Environment.Get(CliEnvironment.ApiKeyVariable) is null
            && context.Environment.IsInteractive
            && SignInWriter.StepsOnTerminal(context))
        {
            KyberwareApiClient anonymous = context.CreateApiClient(new ResolvedProfile(name, server, null, ResolvedProfile.NoCredential, existing));
            if (await ProbeSingleSignOnAsync(context, anonymous, cancellationToken) is { } offered
                && await context.Prompt.ConfirmAsync(SsoQuestion, DefaultSsoAnswer(existing), cancellationToken))
            {
                WarnUnencrypted(context, server, singleSignOn: true);
                return await OidcLogin.RunAsync(context, SingleSignOn(SignInMethod.Browser), offered, cancellationToken);
            }
        }

        WarnUnencrypted(context, server, singleSignOn: false);
        (string key, bool fromEnvironment) = await ReadKeyAsync(context, withToken, cancellationToken);
        string prefix = ApiKeyShape.RequirePrefix(key);

        string source = fromEnvironment ? ResolvedProfile.EnvironmentSource : "login";
        KyberwareApiClient client = context.CreateApiClient(new ResolvedProfile(name, server, key, source, existing));
        TenantResponse? tenant = await VerifyKeyAsync(client, cancellationToken);
        (_, ApiKeyResponse? identity) = await LookUpKeyAsync(client, prefix, cancellationToken);

        string kind = storeKind ?? existing?.CredentialStore ?? CredentialStoreFactory.KeyringKind;
        ICredentialStore? store = null;
        string? replacedKey = null;
        ProfileSettings? kept = null;
        if (fromEnvironment)
        {
            // KYBERWARE_API_KEY is never stored, so the profile goes on describing the key or sign-in it
            // has stored, as long as that credential was issued for this server.
            kept = existing is not null && ServerAddress.Same(existing.Server, server) ? existing : null;
            config.Profiles[name] = new ProfileSettings
            {
                Server = address,
                CredentialStore = kept?.CredentialStore ?? kind,
                KeyPrefix = kept?.KeyPrefix,
                Role = kept?.Role,
                Scopes = kept?.Scopes,
                WorkspaceSlug = kept is not null && (kept.KeyPrefix is not null || IsOidc(kept))
                    ? kept.WorkspaceSlug
                    : tenant?.Slug ?? kept?.WorkspaceSlug,
                SignIn = kept?.SignIn,
                Oidc = kept?.Oidc,
            };
        }
        else
        {
            store = context.CredentialStores(kind);

            // What the store holds under the profile's name now goes back in when config.json cannot
            // be written, so a failed sign-in leaves a working profile working.
            replacedKey = await store.ReadAsync(name, cancellationToken);
            string? otherKey = AnotherKeyHeld(store, replacedKey, prefix, existing);
            await store.SaveAsync(name, key, cancellationToken);
            if (otherKey is not null)
            {
                context.Output.Warning(
                    "The " + store.Name + " entry for profile " + name + " held another " + otherKey + ", which was replaced.");
            }

            if (store is FileCredentialStore { IsFallback: true })
            {
                kind = CredentialStoreFactory.FileKind;
                context.Output.Warning("No operating system keyring is available, so the key is kept in a file that only you can read.");
            }

            ProfileSettings? previous = existing is not null && string.Equals(existing.KeyPrefix, prefix, StringComparison.Ordinal)
                ? existing
                : null;
            config.Profiles[name] = new ProfileSettings
            {
                Server = address,
                CredentialStore = kind,
                KeyPrefix = prefix,
                Role = identity?.Role ?? previous?.Role,
                Scopes = identity?.Scopes ?? previous?.Scopes,
                WorkspaceSlug = tenant?.Slug ?? previous?.WorkspaceSlug,
            };
        }

        if (firstProfile
            || !namedForThisRun
            || currentBefore is null
            || !config.Profiles.ContainsKey(currentBefore))
        {
            config.CurrentProfile = name;
        }

        try
        {
            await context.Config.SaveAsync(config, cancellationToken);
        }
        catch
        {
            // config.json still describes the profile as it was. Only when it already described the
            // key just stored, and the store held no other key, is there nothing to give back.
            bool nothingToGiveBack = existing is not null
                && ServerAddress.Same(existing.Server, server)
                && string.Equals(existing.KeyPrefix, prefix, StringComparison.Ordinal)
                && string.Equals(existing.CredentialStore, kind, StringComparison.OrdinalIgnoreCase)
                && (replacedKey is null
                    || (ApiKeyShape.TryGetPrefix(replacedKey, out string? replacedPrefix)
                        && string.Equals(replacedPrefix, prefix, StringComparison.Ordinal)));
            if (store is not null && !nothingToGiveBack && !await RestoreQuietlyAsync(store, name, prefix, replacedKey))
            {
                context.Output.Warning(
                    "The key this sign-in stored for profile " + name + " may still be in " + InSentence(store) + ".\n"
                    + RemoveByHand(store, name, prefix));
            }

            throw;
        }

        if (fromEnvironment && existing is not null && kept is null)
        {
            await DropStaleKeyAsync(context, name, existing, address, cancellationToken);
            await ForgetPreviousSessionAsync(context, existing, name, cancellationToken);
        }

        if (store is not null && existing is not null)
        {
            if (IsOidc(existing))
            {
                // The profile signed in with single sign-on before: config.json no longer records that sign-in,
                // so its entries go, whatever store they are in. It is not revoked at the identity provider.
                await ForgetPreviousSessionAsync(context, existing, name, cancellationToken);
            }
            else if (!string.Equals(existing.CredentialStore, kind, StringComparison.OrdinalIgnoreCase))
            {
                await ForgetCredentialAsync(context, existing, name, store, cancellationToken);
            }
        }

        string? currentAfter = ProfileCommands.CurrentProfile(config);
        bool current = string.Equals(currentAfter, name, StringComparison.Ordinal);

        if (tenant is null)
        {
            context.Output.Warning("The key is valid but may not read its workspace: it lacks the tenants:read scope.");
        }

        LoginResult result = new()
        {
            Profile = name,
            Server = address,
            Workspace = tenant,
            KeyPrefix = prefix,
            Role = identity?.Role,
            Scopes = identity?.Scopes,
            SignIn = ProfileSettings.ApiKeySignIn,
            CredentialSource = store?.Name ?? ResolvedProfile.EnvironmentSource,
            CredentialStored = store is not null,
            Current = current,
        };

        if (context.IsMachineFormat)
        {
            context.Output.WriteDetails(result, LoginRows(result));
        }
        else
        {
            context.Output.Success(tenant is null
                ? "Signed in to " + address
                : "Signed in to " + address + " · workspace " + tenant.Name + " (" + tenant.Slug + ")");
            context.Output.Info(store is null
                ? "Key " + prefix + " comes from KYBERWARE_API_KEY and was not stored. Profile " + name + " keeps the server address."
                : "Key " + prefix + " is stored in " + Location(store, name) + " for profile " + name + ".");
            if (!current)
            {
                context.Output.Info(
                    "Profile " + currentAfter + " stays the current profile. Use --profile " + name
                    + " or `kyberware profile use " + name + "` to work with this one.");
            }
        }

        if (store is not null && context.Environment.Get(CliEnvironment.ApiKeyVariable) is not null)
        {
            context.Output.Warning("KYBERWARE_API_KEY is set, so commands use that key instead of the one just stored.");
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The CSV rows of <c>kyberware login</c>: always the same columns, with raw values and an empty
    /// field for what is not known; the last three name how the profile signs in, the account and the identity
    /// provider (both empty for an API key).
    /// </summary>
    /// <param name="result">The result of the sign-in.</param>
    /// <returns>The rows, labelled as in the other commands.</returns>
    internal static List<(string Label, string? Value)> LoginRows(LoginResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return
        [
            ("Profile", result.Profile),
            ("Server", result.Server),
            ("Workspace", result.Workspace?.Slug),
            ("Key prefix", result.KeyPrefix),
            ("Role", result.Role),
            ("Scopes", result.Scopes is null ? null : string.Join(' ', result.Scopes)),
            ("Credential", result.CredentialSource),
            ("Stored", result.CredentialStored ? "true" : "false"),
            ("Current", result.Current ? "true" : "false"),
            (SignInLabel, result.SignIn),
            ("Account", result.Account),
            ("Identity provider", result.Issuer),
        ];
    }

    /// <summary>Whether a profile signs in with single sign-on (<c>sign_in: oidc</c>).</summary>
    /// <param name="settings">The profile.</param>
    /// <returns><see langword="true"/> for a single sign-on profile.</returns>
    internal static bool IsOidc(ProfileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return string.Equals(settings.SignIn, ProfileSettings.OidcSignIn, StringComparison.Ordinal);
    }

    /// <summary>The failure for an address that answers a path with 404 or 405: it is not a Kyberware server.</summary>
    /// <param name="serverDisplayName">The server address as the client shows it.</param>
    /// <param name="path">The path that was asked for, for example <see cref="TenantPath"/>.</param>
    /// <param name="cause">The answer.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.Usage"/>).</returns>
    internal static CliException NotKyberwareServer(string serverDisplayName, string path, KyberwareApiException cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        return new CliException(
            "The server at " + serverDisplayName + " does not answer like a Kyberware server: GET " + path
                + " returned HTTP " + cause.StatusCode.ToString(CultureInfo.InvariantCulture) + ".",
            ExitCodes.Usage,
            KyberwareApiClient.ServerAddressHint,
            cause);
    }

    /// <summary>
    /// Whether two stores keep a profile's entries in the same place: the same store, or two file stores over the
    /// same folder (without an operating system keyring, <c>keyring</c> falls back to the very file that
    /// <c>file</c> names).
    /// </summary>
    /// <param name="previous">The store the profile used before.</param>
    /// <param name="current">The store it uses now.</param>
    /// <param name="name">The profile name.</param>
    /// <returns><see langword="true"/> when they are the same place.</returns>
    internal static bool SamePlace(ICredentialStore previous, ICredentialStore current, string name)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        return ReferenceEquals(previous, current)
            || (previous is FileCredentialStore previousFile
                && current is FileCredentialStore currentFile
                && string.Equals(
                    Path.GetFullPath(previousFile.PathFor(name)),
                    Path.GetFullPath(currentFile.PathFor(name)),
                    StringComparison.Ordinal));
    }

    /// <summary>
    /// Checks the sign-in options before anything is read or sent, and picks the single sign-on they ask for.
    /// </summary>
    /// <param name="context">The context of the invocation, for its terminals.</param>
    /// <param name="choices">The options.</param>
    /// <returns>The single sign-on method, or <see langword="null"/> when no option asks for single sign-on.</returns>
    /// <exception cref="CliException">
    /// Options that exclude each other, a port out of range, or single sign-on without the terminals it needs (exit
    /// code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    private static SignInMethod? ChooseSignInMethod(CliContext context, LoginChoices choices)
    {
        string? ssoOption = choices.Sso ? "--sso"
            : choices.NoBrowser ? "--no-browser"
            : choices.Device ? "--device"
            : choices.Port is not null ? "--port"
            : choices.Audience is not null ? "--audience"
            : null;
        if (choices.WithToken && ssoOption is not null)
        {
            throw new CliException("Use either --with-token or " + ssoOption + ", not both.", ExitCodes.Usage);
        }

        if (choices.Device && choices.NoBrowser)
        {
            throw new CliException("Use either --device or --no-browser, not both.", ExitCodes.Usage);
        }

        if (choices.Device && choices.Port is not null)
        {
            throw new CliException("Use either --device or --port, not both.", ExitCodes.Usage);
        }

        if (choices.Audience is { Length: 0 })
        {
            throw new CliException("--audience must not be empty.", ExitCodes.Usage);
        }

        if (choices.Port is int port && port is < OidcConstants.MinPort or > OidcConstants.MaxPort)
        {
            throw new CliException(
                "--port must be between " + OidcConstants.MinPort.ToString(CultureInfo.InvariantCulture) + " and "
                    + OidcConstants.MaxPort.ToString(CultureInfo.InvariantCulture) + ".",
                ExitCodes.Usage);
        }

        if (ssoOption is null)
        {
            return null;
        }

        SignInMethod method = choices.Device ? SignInMethod.Device
            : choices.NoBrowser ? SignInMethod.Paste
            : SignInMethod.Browser;
        if (method == SignInMethod.Device)
        {
            if (!SignInWriter.StepsOnTerminal(context))
            {
                throw new CliException(
                    "Single sign-on needs a terminal to show its steps, and there is no terminal here.",
                    ExitCodes.Usage,
                    SsoNeedsTerminalHint);
            }
        }
        else if (context.Environment.IsInputRedirected || !SignInWriter.StepsOnTerminal(context))
        {
            throw new CliException(
                "Single sign-on in a browser needs a terminal to show its steps and read your answer, and there is no terminal here.",
                ExitCodes.Usage,
                SsoNeedsTerminalHint);
        }

        return method;
    }

    /// <summary>
    /// Asks the server whether it offers single sign-on, for the question of an interactive sign-in. A failure is silent,
    /// and the sign-in then asks for an API key as it always did; only a server that is too old ends the sign-in.
    /// </summary>
    /// <param name="context">The context of the invocation, for the <c>--verbose</c> line.</param>
    /// <param name="anonymous">A client without a credential.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The settings when the server offers a single sign-on that can work, else <see langword="null"/>.</returns>
    private static async Task<AuthConfigResponse?> ProbeSingleSignOnAsync(
        CliContext context,
        KyberwareApiClient anonymous,
        CancellationToken cancellationToken)
    {
        AuthConfigResponse? config = await OidcLogin.TryReadConfigAsync(anonymous, cancellationToken);
        if (config is null)
        {
            return null;
        }

        if (OidcLogin.IsOffered(config))
        {
            return config;
        }

        if (config.OidcEnabled && string.IsNullOrWhiteSpace(config.Audience) && context.Verbose)
        {
            context.WriteVerbose(OidcLogin.NoAudienceLine);
        }

        return null;
    }

    /// <summary>
    /// The default answer of the single sign-on question: no for a profile that signs in with an API key it recorded,
    /// yes otherwise.
    /// </summary>
    /// <param name="existing">The profile as <c>config.json</c> describes it, or <see langword="null"/>.</param>
    /// <returns>The default answer.</returns>
    internal static bool DefaultSsoAnswer(ProfileSettings? existing) =>
        existing is not { KeyPrefix: not null }
        || (existing.SignIn is not null && !string.Equals(existing.SignIn, ProfileSettings.ApiKeySignIn, StringComparison.Ordinal));

    /// <summary>Warns about a server address that uses http, worded for the credential that crosses the network.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="server">The server address.</param>
    /// <param name="singleSignOn">Whether a single sign-on token crosses it rather than an API key.</param>
    private static void WarnUnencrypted(CliContext context, Uri server, bool singleSignOn)
    {
        if (!ServerAddress.IsUnencrypted(server))
        {
            return;
        }

        context.Output.Warning(singleSignOn
            ? "The server address uses http, so the sign-in token crosses the network unencrypted. Use https outside a local test setup."
            : "The server address uses http, so the API key crosses the network unencrypted. Use https outside a local test setup.");
    }

    /// <summary>Where a store keeps a profile's key, for a sentence after "stored in".</summary>
    /// <param name="store">The store.</param>
    /// <param name="name">The profile name.</param>
    /// <returns>The store's name, and for the file store also the file.</returns>
    private static string Location(ICredentialStore store, string name) =>
        store is FileCredentialStore file ? InSentence(file) + " " + file.PathFor(name) : store.Name;

    /// <summary>A store's name inside a sentence, after "in" or "from".</summary>
    /// <param name="store">The store.</param>
    /// <returns>"the credentials file" for the file store; the proper name of a keyring as it is.</returns>
    internal static string InSentence(ICredentialStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is FileCredentialStore ? "the " + store.Name : store.Name;
    }

    /// <summary>
    /// The server to sign in to: <c>--server</c>, then <c>KYBERWARE_SERVER</c>, then the profile, then a
    /// question when the terminal is interactive.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="existing">The profile as it is in the configuration, if any.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>The normalised server address.</returns>
    private static async Task<Uri> ResolveLoginServerAsync(
        CliContext context,
        ProfileSettings? existing,
        CancellationToken cancellationToken)
    {
        string? text = context.ServerOverride
            ?? context.Environment.Get(CliEnvironment.ServerVariable)
            ?? existing?.Server;
        if (text is null)
        {
            if (!context.Environment.IsInteractive)
            {
                throw new CliException(
                    "No server address was given.",
                    ExitCodes.Usage,
                    "Pass --server <url> or set KYBERWARE_SERVER, for example `kyberware login --server https://go.example.com`.");
            }

            text = await context.Prompt.AskAsync(
                "Kyberware server address (for example https://go.example.com):",
                cancellationToken);
        }

        return ServerAddress.Parse(text);
    }

    /// <summary>
    /// Reads the key: standard input with <c>--with-token</c>, then <c>KYBERWARE_API_KEY</c>, then a
    /// prompt that does not echo when the terminal is interactive.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="withToken">Whether <c>--with-token</c> was given.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The trimmed key and whether it came from the environment.</returns>
    /// <exception cref="CliException">
    /// <c>--with-token</c> was given while standard input is a terminal, which would echo the key and
    /// wait without a word (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    private static async Task<(string Key, bool FromEnvironment)> ReadKeyAsync(
        CliContext context,
        bool withToken,
        CancellationToken cancellationToken)
    {
        if (withToken)
        {
            if (!context.Environment.IsInputRedirected)
            {
                throw new CliException(
                    "--with-token reads the API key from a pipe or a file, but standard input is a terminal.",
                    ExitCodes.Usage,
                    "Pipe the key, for example `kyberware login --with-token < key.txt`, or run `kyberware login` without --with-token to be asked for it without echo.");
            }

            string input = await ReadStandardInputAsync(context.Input, cancellationToken);
            return (RequireKey(input, "No API key arrived on standard input."), false);
        }

        string? fromEnvironment = context.Environment.Get(CliEnvironment.ApiKeyVariable);
        if (fromEnvironment is not null)
        {
            return (RequireKey(fromEnvironment, "KYBERWARE_API_KEY is empty."), true);
        }

        if (!context.Environment.IsInteractive)
        {
            throw new CliException("No API key was given.", ExitCodes.Usage, KeyInputHint);
        }

        string typed = await context.Prompt.AskSecretAsync("API key:", cancellationToken);
        return (RequireKey(typed, "No API key was entered."), false);
    }

    /// <summary>Trims a key and refuses an empty one.</summary>
    /// <param name="value">The key as read.</param>
    /// <param name="emptyMessage">The sentence for an empty key.</param>
    /// <returns>The trimmed key, without a byte order mark that an editor may have saved in front of it.</returns>
    private static string RequireKey(string? value, string emptyMessage)
    {
        // U+FEFF is not white space to string.Trim().
        string key = value?.Trim().TrimStart(ByteOrderMark).Trim() ?? string.Empty;
        if (key.Length == 0)
        {
            throw new CliException(emptyMessage, ExitCodes.Usage, KeyInputHint);
        }

        return key;
    }

    /// <summary>Reads standard input to its end, up to <see cref="MaxStandardInput"/> characters.</summary>
    /// <param name="input">Standard input.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The text.</returns>
    private static async Task<string> ReadStandardInputAsync(TextReader input, CancellationToken cancellationToken)
    {
        char[] buffer = new char[MaxStandardInput + 1];
        try
        {
            int total = 0;
            int read;
            while (total < buffer.Length && (read = await input.ReadAsync(buffer.AsMemory(total), cancellationToken)) > 0)
            {
                total += read;
            }

            if (total > MaxStandardInput)
            {
                throw new CliException(
                    "Standard input holds more than one API key.",
                    ExitCodes.Usage,
                    "Pipe only the key to `kyberware login --with-token`.");
            }

            return new string(buffer, 0, total);
        }
        finally
        {
            Array.Clear(buffer);
        }
    }

    /// <summary>Checks the key with <c>GET /api/v1/tenants/me</c>.</summary>
    /// <param name="client">The client, signed in with the key.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The key's workspace, or <see langword="null"/> when the key is valid but may not read it (403).</returns>
    /// <exception cref="CliException">
    /// The server refused the key (exit code <see cref="ExitCodes.Unauthorized"/>), or the address does
    /// not answer like a Kyberware server: 404, 405 or an answer that is not JSON, such as a web page
    /// (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    private static async Task<TenantResponse?> VerifyKeyAsync(KyberwareApiClient client, CancellationToken cancellationToken)
    {
        try
        {
            return await client.GetAsync<TenantResponse>(TenantPath, null, cancellationToken);
        }
        catch (CliException ex) when (ex.InnerException is NotJsonResponseException)
        {
            // The address the user typed is a website rather than the API: a usage error, as for 404.
            throw new CliException(ex.Message, ExitCodes.Usage, ex.Hint, ex.InnerException);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 401)
        {
            throw new CliException(
                KeyRefused,
                ExitCodes.Unauthorized,
                "Check that the key is complete, has not expired or been revoked, and was issued by this server.",
                ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            return null;
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 404 or 405)
        {
            throw NotKyberwareServer(client.ServerDisplayName, TenantPath, ex);
        }
    }

    /// <summary>
    /// Whether a profile's key sits in an operating system keyring that this session cannot reach: the
    /// profile records <c>keyring</c> and a key prefix, but <c>keyring</c> resolved to the file fallback.
    /// </summary>
    /// <param name="settings">The profile as <c>config.json</c> describes it.</param>
    /// <param name="store">The store its <c>credential_store</c> setting resolved to.</param>
    /// <returns><see langword="true"/> when the recorded key is out of reach.</returns>
    /// <remarks>
    /// Sign-in records <c>file</c> whenever it kept the key in the fallback file, so a key recorded as
    /// <c>keyring</c> is in the keyring of another session, for example the desktop one, and the fallback
    /// file can only hold a leftover. Callers may clear that file, but never count it as removing the
    /// profile's key.
    /// </remarks>
    internal static bool IsUnreachableKeyring(ProfileSettings settings, ICredentialStore store)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        return settings.KeyPrefix is not null
            && string.Equals(settings.CredentialStore, CredentialStoreFactory.KeyringKind, StringComparison.OrdinalIgnoreCase)
            && store is FileCredentialStore { IsFallback: true };
    }

    /// <summary>
    /// Whether a profile's single sign-on session sits in an operating system keyring that this session cannot reach:
    /// the profile signs in with single sign-on and records <c>keyring</c>, but <c>keyring</c> resolved to the file
    /// fallback.
    /// </summary>
    /// <param name="settings">The profile as <c>config.json</c> describes it.</param>
    /// <param name="store">The store its <c>credential_store</c> setting resolved to.</param>
    /// <returns><see langword="true"/> when the recorded session is out of reach.</returns>
    /// <remarks>
    /// As for keys (<see cref="IsUnreachableKeyring"/>): a sign-in records <c>file</c> whenever it kept the session in
    /// the fallback file, and a renewal never falls back, so the session is in the keyring of another session and the
    /// fallback file is not where it is.
    /// </remarks>
    internal static bool IsUnreachableKeyringSession(ProfileSettings settings, ICredentialStore store)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        return IsOidc(settings)
            && string.Equals(settings.CredentialStore, CredentialStoreFactory.KeyringKind, StringComparison.OrdinalIgnoreCase)
            && store is FileCredentialStore { IsFallback: true };
    }

    /// <summary>
    /// The warning for a previous single sign-on session left in a keyring this session cannot reach, once
    /// <c>config.json</c> no longer records it: no later command can remove it.
    /// </summary>
    /// <param name="name">The profile name.</param>
    /// <returns>The warning, with the step to take by hand on its second line.</returns>
    internal static string PreviousSessionInUnreachableKeyring(string name) =>
        "The previous sign-in of profile " + name + " is in the operating system keyring, which is not available in this session, so it was not removed.\n"
        + "Remove the Kyberware entries " + name + ".oidc and " + name + ".oidc-1 to " + name + ".oidc-8 from the keyring by hand where it is available.";

    /// <summary>The failure for a key that stays in a keyring this session cannot reach.</summary>
    /// <param name="name">The profile name.</param>
    /// <param name="command">The command to run again where the keyring is available.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.ServerError"/>).</returns>
    internal static CliException KeyringUnreachable(string name, string command) =>
        new(
            "The key of profile " + name + " is in the operating system keyring, which is not available in this session, so it was not removed.",
            ExitCodes.ServerError,
            "Run `" + command + "` where the keyring is available, for example in a desktop session.");

    /// <summary>The advice for a key left in a keyring that this session cannot reach.</summary>
    /// <param name="name">The profile name.</param>
    /// <returns>A sentence.</returns>
    private static string RemoveFromKeyringByHand(string name) =>
        "Remove the Kyberware entry of profile " + name + " from the keyring by hand where it is available.";

    /// <summary>
    /// The step to take by hand for a key that a failed or cancelled clean-up left in a store: no later
    /// command removes it, because the profile no longer records it.
    /// </summary>
    /// <param name="store">The store that may still hold the key.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="prefix">
    /// The public prefix of the key left behind, which tells it apart from a key another configuration
    /// directory stored under the same name; <see langword="null"/> when it is not known.
    /// </param>
    /// <returns>A sentence.</returns>
    private static string RemoveByHand(ICredentialStore store, string name, string? prefix) =>
        store is FileCredentialStore file
            ? "Delete " + file.PathFor(name) + " by hand."
            : "Remove the Kyberware entry of profile " + name + " from " + store.Name + " by hand"
                + (prefix is null ? ", unless another configuration directory uses it." : " if it still holds key " + prefix + ".");

    /// <summary>
    /// What sign-in would replace that the profile cannot show is its own: the value a keyring entry
    /// holds under the profile's name, unless it is the key the profile recorded or the very key being
    /// stored.
    /// </summary>
    /// <param name="store">The store the key goes to.</param>
    /// <param name="held">What the store holds under the profile's name, or <see langword="null"/>.</param>
    /// <param name="prefix">The public prefix of the key being stored.</param>
    /// <param name="existing">The profile as it is in the configuration, if any.</param>
    /// <returns>
    /// "key (prefix …)" or "credential" for a value that may be another configuration directory's,
    /// never the value itself; <see langword="null"/> when storing the key loses nothing of that kind.
    /// </returns>
    /// <remarks>
    /// The file store keeps its file under this configuration directory, so whatever it holds, also as
    /// the fallback of a missing keyring, was stored for this profile.
    /// </remarks>
    private static string? AnotherKeyHeld(ICredentialStore store, string? held, string prefix, ProfileSettings? existing)
    {
        if (held is null || store is FileCredentialStore)
        {
            return null;
        }

        if (!ApiKeyShape.TryGetPrefix(held, out string? heldPrefix))
        {
            return "credential";
        }

        bool ownOrSame = string.Equals(heldPrefix, prefix, StringComparison.Ordinal)
            || string.Equals(heldPrefix, existing?.KeyPrefix, StringComparison.Ordinal);
        return ownOrSame ? null : "key (prefix " + heldPrefix + ")";
    }

    /// <summary>
    /// Removes the key stored under a profile's name, but only a key the profile can show is its own.
    /// Every command that removes a profile's stored key goes through here.
    /// </summary>
    /// <param name="store">The store the profile's <c>credential_store</c> setting resolved to.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="settings">The profile as <c>config.json</c> describes it.</param>
    /// <param name="cancellationToken">Cancels reading and removing.</param>
    /// <returns>
    /// What became of the entry, and the public prefix of the key it holds when that key has the shape
    /// of an API key. The key itself never leaves this method.
    /// </returns>
    /// <exception cref="CliException">The store failed to read or to remove the entry.</exception>
    /// <remarks>
    /// <para>
    /// Operating system keyring entries are named after the profile alone (<c>Kyberware:&lt;profile&gt;</c>
    /// in Windows Credential Manager), so every configuration directory of the same user shares them:
    /// <c>KYBERWARE_CONFIG_DIR</c> does not change the name. An entry there is removed only when the
    /// profile recorded a key prefix and the stored key carries that prefix; anything else may be the
    /// key of another configuration directory's profile of the same name and is left in place.
    /// </para>
    /// <para>
    /// The file store keeps each key at <c>credentials/&lt;profile&gt;</c> under this configuration
    /// directory, a path no other directory uses, also when it stands in for a missing keyring. Its
    /// file is removed as before, without the check: whatever it holds was stored for this profile,
    /// and leaving a key in a file the user asked to clear would only leave a secret behind.
    /// </para>
    /// </remarks>
    internal static async Task<(StoredKeyRemoval Outcome, string? StoredPrefix)> RemoveOwnKeyAsync(
        ICredentialStore store,
        string name,
        ProfileSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(settings);

        if (store is FileCredentialStore)
        {
            return (await store.DeleteAsync(name, cancellationToken) ? StoredKeyRemoval.Removed : StoredKeyRemoval.NotStored, null);
        }

        string? stored = await store.ReadAsync(name, cancellationToken);
        if (stored is null)
        {
            return (StoredKeyRemoval.NotStored, null);
        }

        string? storedPrefix = ApiKeyShape.TryGetPrefix(stored, out string? parsed) ? parsed : null;
        if (settings.KeyPrefix is null)
        {
            return (StoredKeyRemoval.NotRecorded, storedPrefix);
        }

        if (!string.Equals(storedPrefix, settings.KeyPrefix, StringComparison.Ordinal))
        {
            return (StoredKeyRemoval.DifferentKey, storedPrefix);
        }

        // An entry removed since it was read leaves nothing to remove.
        return (await store.DeleteAsync(name, cancellationToken) ? StoredKeyRemoval.Removed : StoredKeyRemoval.NotStored, storedPrefix);
    }

    /// <summary>
    /// The note for an entry that <see cref="RemoveOwnKeyAsync"/> left in place, as <c>logout</c> and
    /// <c>profile remove</c> report it.
    /// </summary>
    /// <param name="store">The store that holds the entry.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="outcome">What became of the entry.</param>
    /// <param name="storedPrefix">The public prefix of the key the entry holds, if it is an API key.</param>
    /// <returns>
    /// The note, on several lines, or <see langword="null"/> when no entry was left in place.
    /// </returns>
    internal static string? EntryLeftInPlace(ICredentialStore store, string name, StoredKeyRemoval outcome, string? storedPrefix)
    {
        ArgumentNullException.ThrowIfNull(store);
        return outcome switch
        {
            StoredKeyRemoval.NotRecorded =>
                "There is no key recorded for profile " + name + ", so nothing was removed.\n" + EntryKept(store, name, outcome, storedPrefix),
            StoredKeyRemoval.DifferentKey => EntryKept(store, name, outcome, storedPrefix),
            _ => null,
        };
    }

    /// <summary>
    /// The sentences every command uses for an entry left in place: what it holds, why it stays and
    /// what the user may do about it.
    /// </summary>
    /// <param name="store">The store that holds the entry.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="outcome">
    /// <see cref="StoredKeyRemoval.DifferentKey"/> when the profile recorded another key,
    /// <see cref="StoredKeyRemoval.NotRecorded"/> when it recorded none.
    /// </param>
    /// <param name="storedPrefix">
    /// The public prefix of the key the entry holds, which is not secret; <see langword="null"/> when the
    /// entry is not an API key, which is then not described at all.
    /// </param>
    /// <returns>The sentences, the step to take on a line of its own.</returns>
    private static string EntryKept(ICredentialStore store, string name, StoredKeyRemoval outcome, string? storedPrefix) =>
        "The " + store.Name + " entry for profile " + name + " holds "
        + (outcome == StoredKeyRemoval.DifferentKey ? "a different " : "a ")
        + (storedPrefix is null ? "credential" : "key (prefix " + storedPrefix + ")")
        + ", which was left in place, because another configuration directory may use it.\n"
        + "If no other configuration directory uses it, remove it by hand.";

    /// <summary>
    /// Removes a profile's key from the store it used before, once the profile names its new store. A
    /// removal that fails or is cancelled is reported as a warning with the step to take by hand: the
    /// sign-in itself is complete, and the profile no longer records the old key, so no later command
    /// removes it.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="existing">The profile as it was before the sign-in.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="current">The store that now holds the key; it is never touched.</param>
    /// <param name="cancellationToken">Cancels the removal; a cancelled removal is reported, not thrown.</param>
    /// <returns>A task that completes when the key is gone or the outcome is reported.</returns>
    /// <remarks>
    /// Only the key the profile recorded is removed (see <see cref="RemoveOwnKeyAsync"/>): a keyring
    /// entry under the profile's name that holds another key, or that the profile never recorded a key
    /// for, may belong to another configuration directory and is left in place with a note. Without an
    /// operating system keyring, <c>keyring</c> falls back to the very file that <c>file</c> names, so
    /// the earlier store can be the current one under another name.
    /// </remarks>
    private static async Task ForgetCredentialAsync(
        CliContext context,
        ProfileSettings existing,
        string name,
        ICredentialStore current,
        CancellationToken cancellationToken)
    {
        // A store this version does not know cannot be opened, so there is nothing it can remove.
        if (!CredentialStoreFactory.IsKnownKind(existing.CredentialStore))
        {
            return;
        }

        ICredentialStore previous = context.CredentialStores(existing.CredentialStore);

        // The same place holds the key just stored, which must stay.
        if (!SamePlace(previous, current, name))
        {
            try
            {
                (StoredKeyRemoval outcome, string? storedPrefix) = await RemoveOwnKeyAsync(previous, name, existing, cancellationToken);
                switch (outcome)
                {
                    case StoredKeyRemoval.Removed:
                        return;
                    case StoredKeyRemoval.NotRecorded:
                        // "There is no key recorded" would contradict the key this sign-in just recorded.
                        context.Output.Info(
                            "Profile " + name + " had no key recorded before this sign-in.\n"
                            + EntryKept(previous, name, outcome, storedPrefix));
                        return;
                    case StoredKeyRemoval.DifferentKey:
                        context.Output.Info(EntryKept(previous, name, outcome, storedPrefix));
                        return;
                    default:
                        break;
                }
            }
            catch (CliException ex)
            {
                context.Output.Warning(
                    "The previous key of profile " + name + " could not be removed from " + InSentence(previous)
                    + ", so it is still stored there. " + ex.Message + "\n" + RemoveByHand(previous, name, existing.KeyPrefix));
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // config.json already names the new store, so the sign-in is complete: say so rather
                // than call the whole command cancelled.
                context.Output.Warning(
                    "The previous key of profile " + name + " was not removed from " + InSentence(previous)
                    + ", because the command was cancelled.\n" + RemoveByHand(previous, name, existing.KeyPrefix));
                return;
            }
        }

        if (IsUnreachableKeyring(existing, previous))
        {
            context.Output.Warning(
                "The previous key of profile " + name + " is in the operating system keyring, which is not available in this session, so it was not removed.\n"
                + RemoveFromKeyringByHand(name));
        }
    }

    /// <summary>
    /// Removes the key a profile recorded once <c>KYBERWARE_API_KEY</c> has moved the profile to a
    /// server that key was not issued for. Runs after <c>config.json</c> names the new server, which
    /// records no key prefix, so the old key is never sent even when it cannot be removed; a removal
    /// that fails or is cancelled is reported as a warning with the step to take by hand, because no
    /// later command can show the key is the profile's any more.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="existing">The profile as it was before the sign-in.</param>
    /// <param name="address">The new server address.</param>
    /// <param name="cancellationToken">Cancels the removal; a cancelled removal is reported, not thrown.</param>
    /// <returns>A task that completes when the key is gone or the outcome is reported.</returns>
    /// <remarks>
    /// Only a key with the recorded prefix is removed, and only from the store the profile named:
    /// keyring entries are named after the profile alone, so any other key under that name may belong
    /// to another configuration directory. When that store is an unreachable keyring, a key with the
    /// prefix in the fallback file is a leftover, cleared without counting as the recorded key.
    /// </remarks>
    private static async Task DropStaleKeyAsync(
        CliContext context,
        string name,
        ProfileSettings existing,
        string address,
        CancellationToken cancellationToken)
    {
        if (existing.KeyPrefix is null || !CredentialStoreFactory.IsKnownKind(existing.CredentialStore))
        {
            return;
        }

        string moved = "Profile " + name + " now points at " + address;
        string staleKey = moved + ", but the key it had stored for " + existing.Server;
        ICredentialStore store = context.CredentialStores(existing.CredentialStore);
        bool unreachable = IsUnreachableKeyring(existing, store);
        try
        {
            string? stored = await store.ReadAsync(name, cancellationToken);
            if (ApiKeyShape.TryGetPrefix(stored, out string? storedPrefix)
                && string.Equals(storedPrefix, existing.KeyPrefix, StringComparison.Ordinal)
                && await store.DeleteAsync(name, cancellationToken)
                && !unreachable)
            {
                context.Output.Warning(moved + ", so the key it had stored for " + existing.Server + " was removed.");
                return;
            }
        }
        catch (CliException ex)
        {
            context.Output.Warning(staleKey + " could not be removed. " + ex.Message + "\n" + RemoveByHand(store, name, existing.KeyPrefix));
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // config.json already names the new server, so the sign-in is complete: say so rather
            // than call the whole command cancelled.
            context.Output.Warning(
                staleKey + " was not removed, because the command was cancelled.\n" + RemoveByHand(store, name, existing.KeyPrefix));
            return;
        }

        if (unreachable)
        {
            context.Output.Warning(
                staleKey + " is in the operating system keyring, which is not available in this session, so it was not removed.\n"
                + RemoveFromKeyringByHand(name));
        }
    }

    /// <summary>
    /// Removes the API key a profile used before a single sign-on, once <c>config.json</c> records the sign-in.
    /// Only the key the profile recorded is removed (see <see cref="RemoveOwnKeyAsync"/>); a removal that fails or is
    /// cancelled is a warning with the step to take by hand, because the sign-in itself is complete.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="existing">The profile as it was before the sign-in, with a key prefix.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="cancellationToken">Cancels the removal; a cancelled removal is reported, not thrown.</param>
    /// <returns>A task that completes when the key is gone or the outcome is reported.</returns>
    /// <remarks>
    /// The key is only removed from this computer: it still works at the server until it is revoked, and the
    /// information says so. A key in an operating system keyring this session cannot reach is named as left there.
    /// </remarks>
    internal static async Task ForgetPreviousKeyAsync(
        CliContext context,
        ProfileSettings existing,
        string name,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(existing);

        if (existing.KeyPrefix is not { } prefix || !CredentialStoreFactory.IsKnownKind(existing.CredentialStore))
        {
            return;
        }

        ICredentialStore store = context.CredentialStores(existing.CredentialStore);
        if (IsUnreachableKeyring(existing, store))
        {
            context.Output.Warning(
                "The previous key of profile " + name + " is in the operating system keyring, which is not available in this session, so it was not removed.\n"
                + RemoveFromKeyringByHand(name));
            return;
        }

        try
        {
            (StoredKeyRemoval outcome, string? storedPrefix) = await RemoveOwnKeyAsync(store, name, existing, cancellationToken);
            if (outcome == StoredKeyRemoval.Removed)
            {
                context.Output.Info(
                    "API key " + prefix + ", which profile " + name + " used before, was removed from " + InSentence(store)
                    + ". It still works at " + existing.Server + " until `kyberware keys revoke " + prefix + "` revokes it.");
            }
            else if (EntryLeftInPlace(store, name, outcome, storedPrefix) is { } note)
            {
                context.Output.Info(note);
            }
        }
        catch (CliException ex)
        {
            context.Output.Warning(
                "The previous key of profile " + name + " could not be removed from " + InSentence(store)
                + ", so it is still stored there. " + ex.Message + "\n" + RemoveByHand(store, name, prefix));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            context.Output.Warning(
                "The previous key of profile " + name + " was not removed from " + InSentence(store)
                + ", because the command was cancelled.\n" + RemoveByHand(store, name, prefix));
        }
    }

    /// <summary>
    /// Removes the single sign-on a profile used before, once <c>config.json</c> no longer records it: after a sign-in
    /// with an API key, or after <c>KYBERWARE_API_KEY</c> moved the profile to another server. The sign-in is not
    /// revoked at the identity provider; its session there ends on its own. A removal that fails or is cancelled is a
    /// warning: the sign-in with the key is complete.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="existing">The profile as it was before; nothing happens unless it signed in with single sign-on.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="cancellationToken">Cancels the removal; a cancelled removal is reported, not thrown.</param>
    /// <returns>A task that completes when the sign-in is gone or the outcome is reported.</returns>
    /// <remarks>
    /// Only the session the profile recorded is removed (see <see cref="OidcSessionStore.RemoveAsync"/>): another
    /// sign-in under the profile's name may belong to another configuration directory. The removal waits for the
    /// profile's <see cref="RefreshLock"/>, so a renewal in another command cannot write the session back meanwhile. A
    /// session in an operating system keyring this session cannot reach is named as left there.
    /// </remarks>
    internal static async Task ForgetPreviousSessionAsync(
        CliContext context,
        ProfileSettings existing,
        string name,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(existing);

        if (!IsOidc(existing) || !CredentialStoreFactory.IsKnownKind(existing.CredentialStore))
        {
            return;
        }

        ICredentialStore store = context.CredentialStores(existing.CredentialStore);
        if (IsUnreachableKeyringSession(existing, store))
        {
            // The fallback file is not where the session is: removing nothing there must not pass for its removal.
            context.Output.Warning(PreviousSessionInUnreachableKeyring(name));
            return;
        }

        string start = "The previous sign-in of profile " + name + " could not be removed from " + InSentence(store) + ". ";
        try
        {
            using RefreshLock fileLock = await RefreshLock.AcquireAsync(
                context.Environment.ConfigDirectory,
                name,
                context.Delay,
                cancellationToken);
            _ = await new OidcSessionStore(store, name).RemoveAsync(existing.Oidc?.SessionId, cancellationToken);
        }
        catch (CliException ex)
        {
            context.Output.Warning(start + ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            context.Output.Warning(start + "The command was cancelled.");
        }
    }

    /// <summary>
    /// Gives a store back the key it held for a profile, or removes the key just stored when it held
    /// none. This is clean-up after another failure, which is the one to report, so its own failures are
    /// not thrown; the caller only learns whether the key just stored may have been left behind.
    /// </summary>
    /// <param name="store">The store.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="prefix">The public prefix of the key this sign-in stored.</param>
    /// <param name="previous">What the store held for the profile before, or <see langword="null"/>.</param>
    /// <returns>
    /// <see langword="false"/> when the key this sign-in stored may still be in the store, because the
    /// entry could not be read or the key could not be removed: no later command removes it, since
    /// <c>config.json</c> does not record it.
    /// </returns>
    /// <remarks>
    /// The entry is touched only while it still holds the key this sign-in stored: a keyring entry is
    /// named after the profile alone, so another configuration directory may have stored its own key
    /// there since, and that key is neither removed nor overwritten.
    /// </remarks>
    private static async Task<bool> RestoreQuietlyAsync(ICredentialStore store, string name, string prefix, string? previous)
    {
        // Not cancellable: the clean-up also runs after Ctrl+C.
        try
        {
            string? stored = await store.ReadAsync(name, CancellationToken.None);
            if (!ApiKeyShape.TryGetPrefix(stored, out string? storedPrefix)
                || !string.Equals(storedPrefix, prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        catch (CliException)
        {
            // Without knowing what the entry holds now, it is left alone.
            return false;
        }

        if (previous is not null)
        {
            try
            {
                await store.SaveAsync(name, previous, CancellationToken.None);
                return true;
            }
            catch (CliException)
            {
                // Then at least the new key must not stay bound to the old server.
            }
        }

        try
        {
            _ = await store.DeleteAsync(name, CancellationToken.None);
            return true;
        }
        catch (CliException)
        {
            // The failure that led here is the one to report; the caller adds the step by hand.
            return false;
        }
    }

    /// <summary>Removes the stored key of one profile or of every profile.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="all">Whether <c>--all</c> was given.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// Only a key a profile can show is its own is removed (see <see cref="RemoveOwnKeyAsync"/>); a
    /// keyring entry left in place is named, by store and key prefix, but its key is never shown. A
    /// profile whose own key is gone is still signed out. Ctrl+C during <c>--all</c> signs out no further profile (one
    /// whose revocation it ended is still signed out, as without <c>--all</c>); what was done so far is reported, and
    /// the command then ends as cancelled.
    /// </remarks>
    private static async Task<int> LogoutAsync(CliContext context, bool all, CancellationToken cancellationToken)
    {
        CliConfig config = await context.Config.LoadAsync(cancellationToken);
        int exitCode = ExitCodes.Success;

        if (all)
        {
            if (config.Profiles.Count == 0)
            {
                context.Output.Info("There are no profiles to sign out of.");
            }
            else
            {
                // Each profile on its own: a store that fails for one profile neither stops the others
                // nor keeps config.json from recording the keys and sign-ins that are gone.
                int removedKeys = 0;
                int removedSessions = 0;
                List<string> leftInPlace = [];
                List<(bool Warning, string Text)> providerNotes = [];
                List<(string Name, CliException Error)> failed = [];
                bool cancelled = false;
                try
                {
                    foreach (string name in config.Profiles.Keys.ToArray())
                    {
                        string command = "kyberware logout" + CliContext.ProfileFlag(name);
                        try
                        {
                            if (IsOidc(config.Profiles[name]))
                            {
                                OidcSignOutResult result = await SignOutOfSessionAsync(context, config, name, command, cancellationToken);
                                removedSessions += result.Removal == StoredKeyRemoval.Removed ? 1 : 0;
                                if (SessionLeftInPlace(result.Store, name, result.Removal) is { } note)
                                {
                                    leftInPlace.Add(note);
                                }

                                providerNotes.AddRange(OidcSignOut.Notes(result)
                                    .Select(providerNote => (providerNote.Warning, "Profile " + name + ": " + OidcText.LowerFirst(providerNote.Text))));
                            }
                            else
                            {
                                (StoredKeyRemoval outcome, string? storedPrefix, ICredentialStore store) =
                                    await SignOutAsync(context, config, name, command, cancellationToken);
                                removedKeys += outcome == StoredKeyRemoval.Removed ? 1 : 0;
                                if (EntryLeftInPlace(store, name, outcome, storedPrefix) is { } note)
                                {
                                    leftInPlace.Add(note);
                                }
                            }
                        }
                        catch (CliException ex)
                        {
                            failed.Add((name, ex));
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            // Ctrl+C, also one that only ended an earlier profile's revocation: this profile and the
                            // rest stay as they are, and what was done so far is still reported below.
                            cancelled = true;
                            break;
                        }
                    }
                }
                finally
                {
                    // Not cancellable: the keys and sign-ins removed so far must not stay recorded after Ctrl+C.
                    await context.Config.SaveAsync(config, CancellationToken.None);
                }

                int removed = removedKeys + removedSessions;
                if (removed > 0)
                {
                    context.Output.Success(SignedOutSummary(removedKeys, removedSessions));
                }
                else if (failed.Count == 0 && !cancelled)
                {
                    context.Output.Info(leftInPlace.Count == 0
                        ? "No profile had a stored key or sign-in."
                        : "No profile had a stored key or sign-in of its own, so nothing was removed.");
                }

                foreach (string note in leftInPlace)
                {
                    context.Output.Info(note);
                }

                foreach ((bool warning, string text) in providerNotes)
                {
                    WriteNote(context.Output, warning, text);
                }

                foreach ((string name, CliException error) in failed)
                {
                    context.Output.Error(
                        new CliError("Profile " + name + " was not signed out. " + error.Message, error.Hint, error.ExitCode),
                        context.Verbose,
                        traceId: null);
                }

                if (cancelled)
                {
                    // Reported above; Ctrl+C that stopped the profiles still ends the command as cancelled (exit code 130).
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (failed.Count > 0)
                {
                    exitCode = failed[0].Error.ExitCode;
                }
            }
        }
        else
        {
            string name = context.SelectProfileName(config);
            if (!config.Profiles.TryGetValue(name, out ProfileSettings? settings))
            {
                throw ProfileCommands.ProfileNotFound(name);
            }

            if (IsOidc(settings))
            {
                OidcSignOutResult result = await SignOutOfSessionAsync(
                    context,
                    config,
                    name,
                    "kyberware logout" + CliContext.ProfileFlag(name),
                    cancellationToken);

                // Not cancellable: the sign-in is gone, also after Ctrl+C during its revocation.
                await context.Config.SaveAsync(config, CancellationToken.None);
                WriteSessionSignOut(context.Output, name, settings.Server, result);
                return FinishLogout(context, exitCode);
            }

            (StoredKeyRemoval outcome, string? storedPrefix, ICredentialStore store) =
                await SignOutAsync(context, config, name, "kyberware logout" + CliContext.ProfileFlag(name), cancellationToken);
            await context.Config.SaveAsync(config, cancellationToken);
            switch (outcome)
            {
                case StoredKeyRemoval.Removed:
                    context.Output.Success(
                        "Signed out of profile " + name + ": the key was removed from " + InSentence(store)
                        + ". The profile keeps the server " + settings.Server + ".");
                    break;
                case StoredKeyRemoval.DifferentKey:
                    context.Output.Info(
                        "Profile " + name + " has no stored key of its own, so nothing was removed.\n"
                        + EntryKept(store, name, outcome, storedPrefix));
                    break;
                case StoredKeyRemoval.NotRecorded:
                    context.Output.Info(EntryLeftInPlace(store, name, outcome, storedPrefix)!);
                    break;
                default:
                    context.Output.Info("Profile " + name + " has no stored key, so there was nothing to remove.");
                    break;
            }
        }

        return FinishLogout(context, exitCode);
    }

    /// <summary>Ends <c>kyberware logout</c>: warns when <c>KYBERWARE_API_KEY</c> still wins over every profile.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="exitCode">The exit code of the sign-out.</param>
    /// <returns><paramref name="exitCode"/>.</returns>
    private static int FinishLogout(CliContext context, int exitCode)
    {
        if (context.Environment.Get(CliEnvironment.ApiKeyVariable) is not null)
        {
            context.Output.Warning("KYBERWARE_API_KEY is still set, so commands keep using that key.");
        }

        return exitCode;
    }

    /// <summary>The success line of <c>kyberware logout --all</c>, by what it removed.</summary>
    /// <param name="keys">The number of profiles whose stored key was removed.</param>
    /// <param name="sessions">The number of profiles whose stored sign-in was removed.</param>
    /// <returns>The line.</returns>
    private static string SignedOutSummary(int keys, int sessions)
    {
        if (sessions == 0)
        {
            return keys == 1
                ? "Signed out: removed the stored key of 1 profile."
                : string.Create(CultureInfo.InvariantCulture, $"Signed out: removed the stored keys of {keys} profiles.");
        }

        if (keys == 0)
        {
            return sessions == 1
                ? "Signed out: removed the stored sign-in of 1 profile."
                : string.Create(CultureInfo.InvariantCulture, $"Signed out: removed the stored sign-ins of {sessions} profiles.");
        }

        return string.Create(CultureInfo.InvariantCulture, $"Signed out: removed the stored keys and sign-ins of {keys + sessions} profiles.");
    }

    /// <summary>
    /// Signs out of a single sign-on profile (<see cref="OidcSignOut.RunAsync"/>) and forgets its session in the
    /// configuration: the session id, the account and the time of the sign-in go, while the issuer, client id,
    /// audience, endpoints, scopes and redirect port stay for the next sign-in.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="config">The configuration, updated in place once the sign-in is handled.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="command">The command that signs out of this profile, for the hint of an unreachable keyring.</param>
    /// <param name="cancellationToken">Cancels the sign-out; Ctrl+C during the revocation only ends the revocation.</param>
    /// <returns>What became of the sign-in.</returns>
    /// <exception cref="CliException">
    /// The sign-in is in a keyring this session cannot reach, or the store failed; the profile is left as it was.
    /// </exception>
    private static async Task<OidcSignOutResult> SignOutOfSessionAsync(
        CliContext context,
        CliConfig config,
        string name,
        string command,
        CancellationToken cancellationToken)
    {
        ProfileSettings settings = config.Profiles[name];
        OidcSignOutResult result = await OidcSignOut.RunAsync(context, name, settings, command, cancellationToken);
        config.Profiles[name] = SignedOut(settings);
        return result;
    }

    /// <summary>A single sign-on profile without its session: what <c>config.json</c> keeps after a sign-out.</summary>
    /// <param name="settings">The profile.</param>
    /// <returns>The profile without session id, account, time of sign-in, key prefix, role and scopes.</returns>
    internal static ProfileSettings SignedOut(ProfileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with
        {
            Oidc = settings.Oidc is { } oidc ? oidc with { SessionId = null, Account = null, SignedInAt = null } : null,
            KeyPrefix = null,
            Role = null,
            Scopes = null,
        };
    }

    /// <summary>Reports the sign-out of a single sign-on profile: what became of its sign-in, then the identity provider's notes.</summary>
    /// <param name="output">The output.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="server">The server the profile keeps.</param>
    /// <param name="result">The sign-out.</param>
    private static void WriteSessionSignOut(IOutputWriter output, string name, string server, OidcSignOutResult result)
    {
        switch (result.Removal)
        {
            case StoredKeyRemoval.Removed:
                output.Success(
                    "Signed out of profile " + name + ": the sign-in was "
                    + (result.Revocation == OidcRevocation.Revoked ? "ended at the identity provider and removed from " : "removed from ")
                    + InSentence(result.Store) + ". The profile keeps the server " + server + ".");
                break;
            case StoredKeyRemoval.NotStored:
                output.Info(NoStoredSignIn(name));
                break;
            default:
                output.Info(SessionLeftInPlace(result.Store, name, result.Removal)!);
                break;
        }

        foreach ((bool warning, string text) in OidcSignOut.Notes(result))
        {
            WriteNote(output, warning, text);
        }
    }

    /// <summary>The information for a single sign-on profile without a stored sign-in.</summary>
    /// <param name="name">The profile name.</param>
    /// <returns>A sentence.</returns>
    internal static string NoStoredSignIn(string name) => "Profile " + name + " has no stored sign-in, so there was nothing to remove.";

    /// <summary>
    /// The note for sign-in entries that <see cref="OidcSessionStore.RemoveAsync"/> left in place, as <c>logout</c> and
    /// <c>profile remove</c> report it.
    /// </summary>
    /// <param name="store">The store that holds the entries.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="outcome">What became of the entries.</param>
    /// <returns>The note, on several lines, or <see langword="null"/> when nothing was left in place.</returns>
    internal static string? SessionLeftInPlace(ICredentialStore store, string name, StoredKeyRemoval outcome)
    {
        ArgumentNullException.ThrowIfNull(store);

        string kept = "The " + store.Name + " entry for profile " + name
            + " holds another sign-in, which was left in place, because another configuration directory may use it.\n"
            + "If no other configuration directory uses it, remove it by hand.";
        return outcome switch
        {
            StoredKeyRemoval.DifferentKey => kept,
            StoredKeyRemoval.NotRecorded => "There is no sign-in recorded for profile " + name + ", so nothing was removed.\n" + kept,
            _ => null,
        };
    }

    /// <summary>Writes a note as a warning or as an information line.</summary>
    /// <param name="output">The output.</param>
    /// <param name="warning">Whether it is a warning.</param>
    /// <param name="text">The note.</param>
    internal static void WriteNote(IOutputWriter output, bool warning, string text)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (warning)
        {
            output.Warning(text);
        }
        else
        {
            output.Info(text);
        }
    }

    /// <summary>
    /// Removes the stored key of a profile and forgets what the profile recorded about the key; the
    /// server address and the workspace stay.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="config">The configuration, updated in place once the profile's own key is gone.</param>
    /// <param name="name">The profile name.</param>
    /// <param name="command">The command that signs out of this profile, for the hint of a failure.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <returns>
    /// What became of the entry under the profile's name, the public prefix of the key it holds, and
    /// the store.
    /// </returns>
    /// <exception cref="CliException">
    /// The store failed, or the key is in an operating system keyring this session cannot reach; the
    /// profile is left as it was.
    /// </exception>
    /// <remarks>
    /// Only the profile's own key is removed (see <see cref="RemoveOwnKeyAsync"/>). An entry that holds
    /// another key, or that the profile recorded no key for, stays where it is, and the profile is
    /// signed out all the same: its own key is no longer stored. When the profile's key is in a keyring
    /// this session cannot reach, a leftover in the fallback file is cleared, but the profile stays as
    /// it was: its key is still in the keyring, and once the profile forgets the key's prefix no command
    /// could show that key is the profile's.
    /// </remarks>
    private static async Task<(StoredKeyRemoval Outcome, string? StoredPrefix, ICredentialStore Store)> SignOutAsync(
        CliContext context,
        CliConfig config,
        string name,
        string command,
        CancellationToken cancellationToken)
    {
        ProfileSettings settings = config.Profiles[name];
        ICredentialStore store = context.CredentialStores(settings.CredentialStore);
        (StoredKeyRemoval outcome, string? storedPrefix) = await RemoveOwnKeyAsync(store, name, settings, cancellationToken);
        if (IsUnreachableKeyring(settings, store))
        {
            // Whatever the fallback file held was a leftover: the profile's own key is still in the
            // keyring, so neither "removed" nor "nothing to remove" would be true.
            throw KeyringUnreachable(name, command);
        }

        config.Profiles[name] = settings with { KeyPrefix = null, Role = null, Scopes = null };
        return (outcome, storedPrefix, store);
    }

    /// <summary>Shows the server, the profile, the workspace, the key and where the key came from.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> WhoamiAsync(CliContext context, CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient client = context.CreateApiClient(profile);
        if (profile.Kind == CredentialKind.Token)
        {
            return await WhoamiForTokensAsync(context, profile, client, cancellationToken);
        }

        TenantResponse? tenant;
        try
        {
            tenant = await client.GetAsync<TenantResponse>(TenantPath, null, cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            tenant = null;
        }

        string? prefix = ApiKeyShape.TryGetPrefix(profile.Credential, out string? parsed) ? parsed : null;
        bool listVisible = false;
        ApiKeyResponse? key = null;
        if (prefix is not null)
        {
            (listVisible, key) = await LookUpKeyAsync(client, prefix, cancellationToken);
        }

        ProfileSettings? recorded = profile.Settings is { } settings
            && prefix is not null
            && string.Equals(settings.KeyPrefix, prefix, StringComparison.Ordinal)
            && (settings.Role is not null || settings.Scopes is not null)
            ? settings
            : null;

        // A list that is visible but lacks the key means the key is not (or no longer) listed, for
        // example revoked while the server still accepts it from its credential cache.
        string source = key is not null ? WhoamiResult.FromServer
            : listVisible ? WhoamiResult.NotListed
            : recorded is not null ? WhoamiResult.Recorded
            : WhoamiResult.NotVisible;
        string? role = key is not null ? key.Role : recorded?.Role;
        IReadOnlyList<string>? scopes = key is not null ? key.Scopes : recorded?.Scopes;
        bool fromRecord = key is null && recorded is not null;

        string address = ServerAddress.Format(profile.Server);
        WhoamiResult result = new()
        {
            Server = address,
            Profile = profile.Name,
            Workspace = tenant,
            KeyPrefix = prefix,
            KeyName = key?.Name,
            Role = role,
            Scopes = scopes,
            IdentitySource = source,
            CredentialSource = profile.CredentialSource,
        };

        // CSV is for scripts: the same columns every time, raw values, and an empty field for what is
        // not known. The table explains instead.
        List<(string Label, string? Value)> rows = context.Output.Format == OutputFormat.Csv
            ?
            [
                ("Server", address),
                ("Profile", profile.Name),
                ("Workspace", tenant?.Slug),
                ("Key prefix", prefix),
                ("Key name", key?.Name),
                ("Role", role),
                ("Scopes", scopes is null ? null : string.Join(' ', scopes)),
                ("Credential", profile.CredentialSource),
                (SignInLabel, ProfileSettings.ApiKeySignIn),
                ("Account", null),
                ("Identity provider", null),
            ]
            :
            [
                ("Server", address),
                ("Profile", profile.Name),
                ("Workspace", tenant is null ? NotVisible : tenant.Name + " (" + tenant.Slug + ")"),
                ("Key prefix", prefix ?? "none: the credential is not an API key"),
                ("Key name", key?.Name),
                ("Role", Describe(source, fromRecord, role)),
                ("Scopes", Describe(source, fromRecord, scopes is null ? null : DescribeScopes(scopes))),
                ("Credential", profile.CredentialSource),
            ];
        context.Output.WriteDetails(result, rows);

        if (source == WhoamiResult.NotListed)
        {
            context.Output.Warning("This key is not in the workspace's key list: it may have been revoked.");
        }
        else if (source == WhoamiResult.NotVisible && prefix is not null)
        {
            context.Output.Info(RoleNotVisible + " Only admin and owner keys may list the workspace's keys.");
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// <c>kyberware whoami</c> in a token session (single sign-on): the workspace from the server, the account,
    /// identity provider and role of the sign-in, and whether it renews itself. No key list is read: a sign-in has
    /// no key.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="profile">The resolved profile, with a token source.</param>
    /// <param name="client">The client of the token session.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// The role is read from the access token's <c>kyberware_role</c> claim, the server's default claim name; the API
    /// shows no role for a sign-in. A source that describes nothing, as in tests, leaves the rows to the settings.
    /// </remarks>
    private static async Task<int> WhoamiForTokensAsync(
        CliContext context,
        ResolvedProfile profile,
        KyberwareApiClient client,
        CancellationToken cancellationToken)
    {
        TenantResponse? tenant;
        try
        {
            tenant = await client.GetAsync<TenantResponse>(TenantPath, null, cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            tenant = null;
        }

        OidcSessionView? view = profile.Tokens is IOidcSessionInfo info ? await info.DescribeAsync(cancellationToken) : null;
        OidcSettings? oidc = profile.Settings?.Oidc;
        string? account = view?.Account ?? oidc?.Account;
        string? issuer = oidc?.Issuer ?? view?.Issuer;
        string? role = view?.Role;
        string address = ServerAddress.Format(profile.Server);

        WhoamiResult result = new()
        {
            Server = address,
            Profile = profile.Name,
            Workspace = tenant,
            Role = role,
            Scopes = [],
            IdentitySource = role is null ? WhoamiResult.NotKnown : WhoamiResult.FromToken,
            CredentialSource = profile.CredentialSource,
            SignIn = ProfileSettings.OidcSignIn,
            Account = account,
            Issuer = issuer,
            TokenExpiresAt = view?.ExpiresAt,
            Renews = view?.Renews,
        };

        List<(string Label, string? Value)> rows = context.Output.Format == OutputFormat.Csv
            ?
            [
                ("Server", address),
                ("Profile", profile.Name),
                ("Workspace", tenant?.Slug),
                ("Key prefix", null),
                ("Key name", null),
                ("Role", role),
                ("Scopes", null),
                ("Credential", profile.CredentialSource),
                (SignInLabel, ProfileSettings.OidcSignIn),
                ("Account", account),
                ("Identity provider", issuer),
            ]
            :
            [
                ("Server", address),
                ("Profile", profile.Name),
                ("Workspace", tenant is null ? StatusItemWording.NotVisibleToSignIn : tenant.Name + " (" + tenant.Slug + ")"),
                ("Signed in as", account ?? "not known"),
                ("Identity provider", issuer),
                ("Role", role is null ? "not known" : role + " (from the sign-in token)"),
                ("Scopes", NoScopes),
                ("Session", DescribeSession(view, context.LocalTimeZone)),
                ("Credential", profile.CredentialSource),
            ];
        context.Output.WriteDetails(result, rows);

        if (tenant is null)
        {
            context.Output.Info(NoWorkspaceForSignIn);
        }

        return ExitCodes.Success;
    }

    /// <summary>How long a sign-in lasts, as <c>whoami</c> shows it.</summary>
    /// <param name="view">The sign-in, or <see langword="null"/> when the source describes nothing.</param>
    /// <param name="zone">The zone the end is shown in.</param>
    /// <returns>The text, or <see langword="null"/> when nothing is known.</returns>
    private static string? DescribeSession(OidcSessionView? view, TimeZoneInfo zone) => view switch
    {
        null => null,
        { Renews: true } => "renews itself until the identity provider ends it",
        { ExpiresAt: { } end } => "ends " + DisplayFormat.Timestamp(end, zone),
        _ => "ends when its token expires",
    };

    /// <summary>A role or scope value as <c>whoami</c> shows it in a table.</summary>
    /// <param name="source">Where the identity comes from, one of the <see cref="WhoamiResult"/> constants.</param>
    /// <param name="fromRecord">Whether the value was recorded in the profile at sign-in.</param>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    /// <returns>The text to show.</returns>
    private static string? Describe(string source, bool fromRecord, string? value) => source switch
    {
        WhoamiResult.NotVisible => NotVisible,
        _ when value is not null && fromRecord => value + " (recorded at sign-in)",
        WhoamiResult.NotListed when value is null => NotListed,
        _ => value,
    };

    /// <summary>Scopes as <c>whoami</c> shows them.</summary>
    /// <param name="scopes">The scopes; empty means the role alone decides.</param>
    /// <returns>The scopes separated by commas, or <see cref="NoScopes"/> for none.</returns>
    private static string DescribeScopes(IReadOnlyList<string> scopes) =>
        scopes.Count == 0 ? NoScopes : string.Join(", ", scopes);

    /// <summary>The sign-in options of <c>kyberware login</c>, as the command line gave them.</summary>
    /// <param name="WithToken">Whether <c>--with-token</c> was given.</param>
    /// <param name="Sso">Whether <c>--sso</c> was given.</param>
    /// <param name="NoBrowser">Whether <c>--no-browser</c> was given.</param>
    /// <param name="Device">Whether <c>--device</c> was given.</param>
    /// <param name="Port">The value of <c>--port</c>, or <see langword="null"/>.</param>
    /// <param name="Audience">The value of <c>--audience</c>, trimmed, or <see langword="null"/>.</param>
    /// <param name="StoreKind">The value of <c>--credential-store</c>, or <see langword="null"/>.</param>
    private sealed record LoginChoices(
        bool WithToken,
        bool Sso,
        bool NoBrowser,
        bool Device,
        int? Port,
        string? Audience,
        string? StoreKind);
}
