using System.Text.Json;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The single sign-on of <c>kyberware login</c>: reads the server's settings, signs in at its identity provider,
/// verifies the token with the server, stores the sign-in and reports it.
/// </summary>
internal static class OidcLogin
{
    /// <summary>The <c>--verbose</c> line of a probe that found single sign-on without an audience.</summary>
    public const string NoAudienceLine = "The server offers single sign-on but names no token audience, so it is not offered here.";

    /// <summary>
    /// Whether the server's settings offer a single sign-on that can work: on, with an authority, a client id and an
    /// audience that are not blank.
    /// </summary>
    /// <param name="config">The settings.</param>
    /// <returns><see langword="true"/> when the sign-in is offered.</returns>
    public static bool IsOffered(AuthConfigResponse config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.OidcEnabled
            && !string.IsNullOrWhiteSpace(config.Authority)
            && !string.IsNullOrWhiteSpace(config.ClientId)
            && !string.IsNullOrWhiteSpace(config.Audience);
    }

    /// <summary>Reads the server's single sign-on settings for the question of an interactive sign-in.</summary>
    /// <param name="anonymous">A client without a credential.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The settings, or <see langword="null"/> on a failure: the sign-in then asks for an API key.</returns>
    /// <exception cref="CliException">The server is too old, so the user does not have to type a key in vain.</exception>
    public static async Task<AuthConfigResponse?> TryReadConfigAsync(KyberwareApiClient anonymous, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(anonymous);
        try
        {
            return await anonymous.GetAsync<AuthConfigResponse>(OidcConstants.AuthConfigPath, null, cancellationToken);
        }
        catch (CliException ex) when (!ex.IsServerTooOld)
        {
            return null;
        }
        catch (KyberwareApiException)
        {
            return null;
        }
    }

    /// <summary>Reads the server's single sign-on settings for a sign-in the user asked for.</summary>
    /// <param name="anonymous">A client without a credential.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The settings.</returns>
    /// <exception cref="CliException">
    /// The address does not answer like a Kyberware server (exit code <see cref="ExitCodes.Usage"/>), or the server
    /// cannot be reached (exit code <see cref="ExitCodes.ServerError"/>).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server answered with another error.</exception>
    public static async Task<AuthConfigResponse> ReadConfigAsync(KyberwareApiClient anonymous, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(anonymous);
        try
        {
            return await anonymous.GetAsync<AuthConfigResponse>(OidcConstants.AuthConfigPath, null, cancellationToken, retryOnRateLimit: true);
        }
        catch (CliException ex) when (ex.InnerException is NotJsonResponseException)
        {
            // The address the user typed is a website rather than the API: a usage error, as for 404.
            throw new CliException(ex.Message, ExitCodes.Usage, ex.Hint, ex.InnerException);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 404 or 405)
        {
            throw AuthCommands.NotKyberwareServer(anonymous.ServerDisplayName, OidcConstants.AuthConfigPath, ex);
        }
    }

    /// <summary>
    /// Signs in with single sign-on: checks the settings, loads the discovery document, runs the browser, paste or
    /// device sign-in, verifies the token with <c>GET /api/v1/tenants/me</c>, stores the sign-in and reports it.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="request">What <c>kyberware login</c> decided.</param>
    /// <param name="config">The server's single sign-on settings.</param>
    /// <param name="cancellationToken">Ctrl+C.</param>
    /// <returns><see cref="ExitCodes.Success"/>.</returns>
    /// <exception cref="CliException">The sign-in failed.</exception>
    public static async Task<int> RunAsync(
        CliContext context,
        OidcLoginRequest request,
        AuthConfigResponse config,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(config);

        IOutputWriter steps = SignInWriter.For(context);
        ServerSignIn server = ServerSignIn.From(config, request.ServerAddress, steps);

        Action<string>? verbose = null;
        if (context.Verbose)
        {
            verbose = context.WriteVerbose;
        }

        OidcHttp http = new(context.HttpClients(), verbose);
        OidcDiscovery discovery = await OidcDiscovery.LoadAsync(http, server, request.Method, cancellationToken);
        IReadOnlyList<string> scopes = SignInScopes.For(server, discovery);

        int? port = request.Port ?? request.Existing?.Oidc?.RedirectPort;
        OidcTokens tokens = request.Method == SignInMethod.Device
            ? await DeviceSignIn.RunAsync(context, steps, http, server, discovery, scopes, cancellationToken)
            : await BrowserSignIn.RunAsync(context, steps, http, server, discovery, scopes, port, request.Method, cancellationToken);

        JsonElement? access = JwtPayload.TryRead(tokens.AccessToken, out JsonElement accessPayload) ? accessPayload : null;
        string? account = (tokens.IdToken is { } idToken && JwtPayload.TryRead(idToken, out JsonElement idPayload)
                ? JwtPayload.Account(idPayload)
                : null)
            ?? (access is { } payload ? JwtPayload.Account(payload) : null);
        string? role = access is { } claims ? JwtPayload.Role(claims) : null;

        TenantResponse tenant = await VerifyAsync(context, request, server, tokens, access, cancellationToken);
        (ICredentialStore store, string kind) = await StoreAsync(
            context,
            request,
            server,
            discovery,
            scopes,
            tokens,
            account,
            tenant,
            cancellationToken);

        await ForgetPreviousAsync(context, request, store, kind, cancellationToken);
        Report(context, request, discovery, tokens, account, role, tenant, store);
        return ExitCodes.Success;
    }

    /// <summary>Verifies the access token with <c>GET /api/v1/tenants/me</c>; a refused token stores nothing.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="request">What <c>kyberware login</c> decided.</param>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <param name="tokens">The tokens.</param>
    /// <param name="access">The payload of the access token, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The workspace of the sign-in.</returns>
    /// <exception cref="CliException">
    /// The server refused the token (401) or found no workspace or role for it (403) (exit code
    /// <see cref="ExitCodes.Unauthorized"/>), or the address does not answer like a Kyberware server (exit code
    /// <see cref="ExitCodes.Usage"/>).
    /// </exception>
    private static async Task<TenantResponse> VerifyAsync(
        CliContext context,
        OidcLoginRequest request,
        ServerSignIn server,
        OidcTokens tokens,
        JsonElement? access,
        CancellationToken cancellationToken)
    {
        KyberwareApiClient client = context.CreateApiClient(
            new ResolvedProfile(request.ProfileName, request.Server, tokens.AccessToken, "login", request.Existing));
        try
        {
            return await client.GetAsync<TenantResponse>(AuthCommands.TenantPath, null, cancellationToken, retryOnRateLimit: true);
        }
        catch (CliException ex) when (ex.InnerException is NotJsonResponseException)
        {
            throw new CliException(ex.Message, ExitCodes.Usage, ex.Hint, ex.InnerException);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 401)
        {
            IReadOnlyList<string> audiences = access is { } payload ? JwtPayload.Audiences(payload) : [];
            string audience = OidcText.Shown(server.Audience);
            string clientId = OidcText.Shown(server.ClientId);
            if (!audiences.Contains(server.Audience, StringComparer.Ordinal))
            {
                string sent = audiences.Count == 0 ? "no audience" : string.Join(", ", audiences.Select(OidcText.Shown));
                throw new CliException(
                    "The server did not accept the token from the identity provider: the token is for " + sent
                        + ", but the server expects " + audience + ".",
                    ExitCodes.Unauthorized,
                    "Ask the identity provider's administrator to issue tokens for " + audience + " to client " + clientId
                        + ", or the server operator to set the audience the identity provider uses.",
                    ex);
            }

            throw new CliException(
                "The server did not accept the token from the identity provider.",
                ExitCodes.Unauthorized,
                "Ask the server operator to check its single sign-on settings (identity provider "
                    + OidcText.Shown(server.Authority.OriginalString) + ", audience " + audience
                    + "); the server's log says why it refused the token.",
                ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw new CliException(
                "The server accepted the sign-in, but it found no active workspace or no role for your account.",
                ExitCodes.Unauthorized,
                "Your account needs a workspace and a role from the identity provider, by default the claims kyberware_tenant (the"
                    + " workspace slug) and kyberware_role (owner, admin, editor or viewer). Ask its administrator; a suspended"
                    + " workspace also refuses sign-ins.",
                ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 404 or 405)
        {
            throw AuthCommands.NotKyberwareServer(client.ServerDisplayName, AuthCommands.TenantPath, ex);
        }
    }

    /// <summary>
    /// Stores the sign-in under the profile's refresh lock: the session in the credential store, then the profile in
    /// <c>config.json</c>. When <c>config.json</c> cannot be written, the store gets back what it held.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="request">What <c>kyberware login</c> decided.</param>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <param name="discovery">The discovery document.</param>
    /// <param name="scopes">The scopes the sign-in asked for.</param>
    /// <param name="tokens">The tokens.</param>
    /// <param name="account">The account, for display.</param>
    /// <param name="tenant">The workspace.</param>
    /// <param name="cancellationToken">Cancels the lock, the writes and the save.</param>
    /// <returns>The store that holds the sign-in, and its kind as <c>config.json</c> records it.</returns>
    private static async Task<(ICredentialStore Store, string Kind)> StoreAsync(
        CliContext context,
        OidcLoginRequest request,
        ServerSignIn server,
        OidcDiscovery discovery,
        IReadOnlyList<string> scopes,
        OidcTokens tokens,
        string? account,
        TenantResponse tenant,
        CancellationToken cancellationToken)
    {
        string name = request.ProfileName;
        string kind = request.StoreKind ?? request.Existing?.CredentialStore ?? CredentialStoreFactory.KeyringKind;
        ICredentialStore store = context.CredentialStores(kind);
        OidcSessionStore sessions = new(store, name);

        using RefreshLock fileLock = await RefreshLock.AcquireAsync(context.Environment.ConfigDirectory, name, context.Delay, cancellationToken);
        OidcStoreSnapshot snapshot = await sessions.SnapshotAsync(cancellationToken);
        try
        {
            string sessionId = OidcRandom.Hex(16);
            await sessions.WriteAsync(new OidcSession(sessionId, tokens.AccessToken, tokens.RefreshToken, tokens.ExpiresAt), cancellationToken);
            if (store is FileCredentialStore { IsFallback: true })
            {
                kind = CredentialStoreFactory.FileKind;
                context.Output.Warning("No operating system keyring is available, so the sign-in is kept in a file that only you can read.");
            }

            int? redirectPort = request.Method == SignInMethod.Device
                ? request.Existing?.Oidc?.RedirectPort
                : request.Port ?? request.Existing?.Oidc?.RedirectPort;
            CliConfig config = request.Config;
            config.Profiles[name] = new ProfileSettings
            {
                Server = request.ServerAddress,
                CredentialStore = kind,
                SignIn = ProfileSettings.OidcSignIn,
                Oidc = new OidcSettings
                {
                    Issuer = discovery.Issuer,
                    ClientId = server.ClientId,
                    Audience = server.Audience,
                    Scopes = scopes,
                    TokenEndpoint = discovery.TokenEndpoint.AbsoluteUri,
                    RevocationEndpoint = discovery.RevocationEndpoint?.AbsoluteUri,
                    RedirectPort = redirectPort,
                    SessionId = sessionId,
                    Account = account,
                    SignedInAt = context.Now,
                },
                KeyPrefix = null,
                Role = null,
                Scopes = null,
                WorkspaceSlug = tenant.Slug,
            };

            if (request.FirstProfile
                || !request.NamedForThisRun
                || request.CurrentBefore is null
                || !config.Profiles.ContainsKey(request.CurrentBefore))
            {
                config.CurrentProfile = name;
            }

            await context.Config.SaveAsync(config, cancellationToken);
        }
        catch
        {
            // config.json still describes the profile as it was, so the store gets back what it held.
            if (!await RestoreQuietlyAsync(sessions, snapshot))
            {
                context.Output.Warning(
                    "The sign-in this command stored for profile " + name + " may still be in " + AuthCommands.InSentence(store) + ".\n"
                    + RemoveByHand(store, name));
            }

            throw;
        }

        return (store, kind);
    }

    /// <summary>
    /// Removes the credential the profile used before, once <c>config.json</c> names the new sign-in: a previous API key,
    /// or a previous sign-in in another store. A replaced sign-in is not revoked at the identity provider. A previous
    /// sign-in in an operating system keyring this session cannot reach is named as left there.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="request">What <c>kyberware login</c> decided.</param>
    /// <param name="current">The store that now holds the sign-in; it is never touched.</param>
    /// <param name="kind">The kind of that store.</param>
    /// <param name="cancellationToken">Cancels the removal; a cancelled removal is reported, not thrown.</param>
    /// <returns>A task that completes when the previous credential is gone or the outcome is reported.</returns>
    /// <remarks>
    /// The removal of a previous sign-in waits for the profile's <see cref="RefreshLock"/>, so a renewal in another
    /// command cannot write the session back meanwhile. A lock that is not released in time, or Ctrl+C while waiting
    /// for it, leaves the session in place with a warning.
    /// </remarks>
    private static async Task ForgetPreviousAsync(
        CliContext context,
        OidcLoginRequest request,
        ICredentialStore current,
        string kind,
        CancellationToken cancellationToken)
    {
        if (request.Existing is not { } existing || !CredentialStoreFactory.IsKnownKind(existing.CredentialStore))
        {
            return;
        }

        string name = request.ProfileName;
        if (!AuthCommands.IsOidc(existing))
        {
            if (existing.KeyPrefix is not null)
            {
                await AuthCommands.ForgetPreviousKeyAsync(context, existing, name, cancellationToken);
            }

            return;
        }

        ICredentialStore previous = context.CredentialStores(existing.CredentialStore);
        if (AuthCommands.IsUnreachableKeyringSession(existing, previous))
        {
            // The previous session is in the keyring of another session, not in the fallback file that keyring resolved
            // to here: the new session replaced nothing of it, and no later command can reach it.
            context.Output.Warning(AuthCommands.PreviousSessionInUnreachableKeyring(name));
            return;
        }

        if (string.Equals(existing.CredentialStore, kind, StringComparison.OrdinalIgnoreCase) || AuthCommands.SamePlace(previous, current, name))
        {
            // The new session replaced the entries of the old one.
            return;
        }

        string start = "The previous sign-in of profile " + name + " could not be removed from " + AuthCommands.InSentence(previous) + ". ";
        try
        {
            // The lock of StoreAsync ended with it: a renewal in another command that read the previous session may
            // hold the lock now, and without it here that renewal would write the rotated session back after the removal.
            using RefreshLock fileLock = await RefreshLock.AcquireAsync(
                context.Environment.ConfigDirectory,
                name,
                context.Delay,
                cancellationToken);
            _ = await new OidcSessionStore(previous, name).RemoveAsync(existing.Oidc?.SessionId, cancellationToken);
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

    /// <summary>Writes the result: the success lines in a table, the <see cref="LoginResult"/> in the other formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="request">What <c>kyberware login</c> decided.</param>
    /// <param name="discovery">The discovery document.</param>
    /// <param name="tokens">The tokens.</param>
    /// <param name="account">The account, or <see langword="null"/>.</param>
    /// <param name="role">The role of the access token, or <see langword="null"/>.</param>
    /// <param name="tenant">The workspace.</param>
    /// <param name="store">The store that holds the sign-in.</param>
    private static void Report(
        CliContext context,
        OidcLoginRequest request,
        OidcDiscovery discovery,
        OidcTokens tokens,
        string? account,
        string? role,
        TenantResponse tenant,
        ICredentialStore store)
    {
        string name = request.ProfileName;
        string? currentAfter = ProfileCommands.CurrentProfile(request.Config);
        bool current = string.Equals(currentAfter, name, StringComparison.Ordinal);

        LoginResult result = new()
        {
            Profile = name,
            Server = request.ServerAddress,
            Workspace = tenant,
            SignIn = ProfileSettings.OidcSignIn,
            Account = account,
            Issuer = discovery.Issuer,
            Role = role,
            CredentialSource = store.Name,
            CredentialStored = true,
            Current = current,
            Renews = tokens.RefreshToken is not null,
        };

        if (context.IsMachineFormat)
        {
            context.Output.WriteDetails(result, AuthCommands.LoginRows(result));
        }
        else
        {
            string where = store is FileCredentialStore file ? "the credentials folder " + file.DirectoryPath : store.Name;
            context.Output.Success("Signed in to " + request.ServerAddress + " · workspace " + tenant.Name + " (" + tenant.Slug + ")");
            context.Output.Info(account is null
                ? "The sign-in is stored in " + where + " for profile " + name + "."
                : "The sign-in of " + account + " is stored in " + where + " for profile " + name + ".");
        }

        if (tokens.RefreshToken is null)
        {
            context.Output.Warning(tokens.ExpiresAt is { } end
                ? "The identity provider gave no refresh token, so this sign-in ends at " + DisplayFormat.Timestamp(end, context.LocalTimeZone)
                    + "; then run `kyberware login` again."
                : "The identity provider gave no refresh token, so this sign-in ends when its token expires; then run `kyberware login`"
                    + " again.");
        }

        if (!context.IsMachineFormat && !current)
        {
            context.Output.Info(
                "Profile " + currentAfter + " stays the current profile. Use --profile " + name
                + " or `kyberware profile use " + name + "` to work with this one.");
        }

        if (context.Environment.Get(CliEnvironment.ApiKeyVariable) is not null)
        {
            context.Output.Warning("KYBERWARE_API_KEY is set, so commands use that key instead of the sign-in just stored.");
        }
    }

    /// <summary>
    /// Puts back what the store held before the sign-in. This is clean-up after another failure, which is the one to
    /// report, so its own failures are not thrown.
    /// </summary>
    /// <param name="sessions">The profile's entries.</param>
    /// <param name="snapshot">What they held before.</param>
    /// <returns><see langword="false"/> when the sign-in just stored may still be in the store.</returns>
    private static async Task<bool> RestoreQuietlyAsync(OidcSessionStore sessions, OidcStoreSnapshot snapshot)
    {
        try
        {
            // Not cancellable: the clean-up also runs after Ctrl+C.
            await sessions.RestoreAsync(snapshot, CancellationToken.None);
            return true;
        }
        catch (CliException)
        {
            return false;
        }
    }

    /// <summary>The step to take by hand for a sign-in a failed clean-up left in a store.</summary>
    /// <param name="store">The store.</param>
    /// <param name="name">The profile name.</param>
    /// <returns>A sentence.</returns>
    private static string RemoveByHand(ICredentialStore store, string name) =>
        store is FileCredentialStore file
            ? "Delete the files " + name + ".oidc and " + name + ".oidc-1 to " + name + ".oidc-8 in " + file.DirectoryPath + " by hand."
            : "Remove the Kyberware entries " + name + ".oidc and " + name + ".oidc-1 to " + name + ".oidc-8 from " + store.Name + " by hand.";
}
