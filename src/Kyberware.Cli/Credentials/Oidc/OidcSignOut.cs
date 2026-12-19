using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Signs out of a profile that signs in with single sign-on, for <c>kyberware logout</c> and <c>kyberware profile
/// remove</c>: ends the sign-in at the identity provider where it offers revocation (RFC 7009), then removes the
/// stored sign-in. The caller updates <c>config.json</c>.
/// </summary>
internal static class OidcSignOut
{
    /// <summary>The note when the identity provider offers no revocation.</summary>
    public const string NotOfferedNote =
        "The identity provider offers no way to end the sign-in from the CLI, so its session there ends on its own. Sign out in"
        + " the browser to end it sooner.";

    /// <summary>The note when the user cancelled the revocation.</summary>
    public const string CancelledNote =
        "The sign-in was not ended at the identity provider, because the command was cancelled. Its session there ends on its own.";

    /// <summary>
    /// Signs out, under the profile's <see cref="RefreshLock"/>: refuses a keyring this session cannot reach, revokes
    /// the stored session when it is readable and the one <c>config.json</c> records, then removes it.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="settings">The profile, with <c>sign_in: oidc</c>.</param>
    /// <param name="retryCommand">The command that signs out of this profile, for the hint of an unreachable keyring.</param>
    /// <param name="cancellationToken">
    /// Cancels the lock and the read; Ctrl+C during the revocation only ends the revocation, and the removal goes on.
    /// </param>
    /// <returns>What became of the stored sign-in and of the sign-in at the identity provider.</returns>
    /// <exception cref="CliException">
    /// The sign-in is in an operating system keyring this session cannot reach (exit code
    /// <see cref="ExitCodes.ServerError"/>), or the credential store failed.
    /// </exception>
    public static async Task<OidcSignOutResult> RunAsync(
        CliContext context,
        string profile,
        ProfileSettings settings,
        string retryCommand,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(retryCommand);

        ICredentialStore store = context.CredentialStores(settings.CredentialStore);
        if (string.Equals(settings.CredentialStore, CredentialStoreFactory.KeyringKind, StringComparison.OrdinalIgnoreCase)
            && store is FileCredentialStore { IsFallback: true })
        {
            throw new CliException(
                "The sign-in of profile " + profile + " is in the operating system keyring, which is not available in this session,"
                    + " so it was not removed.",
                ExitCodes.ServerError,
                "Run `" + retryCommand + "` where the keyring is available, for example in a desktop session.");
        }

        OidcSessionStore sessions = new(store, profile);
        using RefreshLock fileLock = await RefreshLock.AcquireAsync(context.Environment.ConfigDirectory, profile, context.Delay, cancellationToken);

        string? recorded = settings.Oidc?.SessionId;
        OidcSessionRead read = await sessions.ReadAsync(cancellationToken);
        OidcRevocation revocation = OidcRevocation.NothingToRevoke;
        string? problem = null;
        if (read is { State: OidcSessionState.Read, Session: { } session }
            && settings.Oidc is { } oidc
            && string.Equals(session.SessionId, recorded, StringComparison.Ordinal))
        {
            (revocation, problem) = await RevokeAsync(context, oidc, session, cancellationToken);
        }

        // Not cancellable: removing the local copy is the promise of a sign-out.
        StoredKeyRemoval removal = await sessions.RemoveAsync(recorded, CancellationToken.None);
        return new OidcSignOutResult(removal, revocation, problem, store);
    }

    /// <summary>The notes about the identity provider after a sign-out: none, an information or a warning.</summary>
    /// <param name="result">The sign-out.</param>
    /// <returns>Each note, and whether it is a warning.</returns>
    public static IReadOnlyList<(bool Warning, string Text)> Notes(OidcSignOutResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Revocation == OidcRevocation.NotOffered)
        {
            return [(false, NotOfferedNote)];
        }

        if (result.Revocation == OidcRevocation.Failed)
        {
            return
            [
                (true, "The identity provider could not end the sign-in: " + (result.Problem ?? OidcHttp.TimedOut)
                    + ". Its session there ends on its own; sign out in the browser to end it sooner."),
            ];
        }

        return result.Revocation == OidcRevocation.Cancelled ? [(true, CancelledNote)] : [];
    }

    /// <summary>
    /// Asks the identity provider to end the sign-in: the refresh token, else the access token, within 15 seconds.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="oidc">The recorded settings: the revocation endpoint and the client id.</param>
    /// <param name="session">The stored session.</param>
    /// <param name="cancellationToken">Ctrl+C, which ends the revocation as cancelled.</param>
    /// <returns>What became of the revocation, and why it failed.</returns>
    private static async Task<(OidcRevocation Revocation, string? Problem)> RevokeAsync(
        CliContext context,
        OidcSettings oidc,
        OidcSession session,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(oidc.RevocationEndpoint)
            || string.IsNullOrWhiteSpace(oidc.ClientId)
            || !Uri.TryCreate(oidc.RevocationEndpoint, UriKind.Absolute, out Uri? endpoint)
            || endpoint.Scheme is not ("http" or "https"))
        {
            return (OidcRevocation.NotOffered, null);
        }

        bool refresh = session.RefreshToken is not null;
        List<KeyValuePair<string, string>> form =
        [
            new("token", session.RefreshToken ?? session.AccessToken),
            new("token_type_hint", refresh ? "refresh_token" : "access_token"),
            new("client_id", oidc.ClientId),
        ];

        Action<string>? verbose = null;
        if (context.Verbose)
        {
            verbose = context.WriteVerbose;
        }

        OidcHttp http = new(context.HttpClients(), verbose);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(OidcConstants.RevocationTimeout);
        try
        {
            string? problem = await http.TryPostFormAsync(endpoint, form, limit.Token);
            return problem is null ? (OidcRevocation.Revoked, null) : (OidcRevocation.Failed, problem);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (OidcRevocation.Cancelled, null);
        }
        catch (OperationCanceledException)
        {
            return (OidcRevocation.Failed, OidcHttp.TimedOut);
        }
    }
}
