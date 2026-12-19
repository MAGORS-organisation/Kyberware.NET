using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Overview;

/// <summary>
/// The document <c>kyberware status</c> writes in the JSON and YAML formats:
/// <c>{"cli_version","server","profile","workspace"?,"setup":{"done","total","steps"},"health","needs_attention","sign_in"}</c>.
/// </summary>
internal sealed record StatusReport
{
    /// <summary>
    /// The end of the API keys check when every owner key that can manage API keys expires soon, for an API key.
    /// </summary>
    internal const string NobodyManagesKeys = "; after that nobody can create or revoke API keys";

    /// <summary>The same end for a token session, whose owners manage keys without any key.</summary>
    internal const string OnlySingleSignOnManagesKeys =
        "; after that only owners who sign in with single sign-on can create or revoke API keys";

    /// <summary>The API keys check for the bootstrap key still in place.</summary>
    internal const string BootstrapKeyText = BootstrapKey.DefaultName + " is an Owner key without expiry";

    /// <summary>The one step a token session takes about the bootstrap key: it needs no owner key of its own.</summary>
    internal const string RevokeBootstrapCommand = "kyberware keys revoke " + BootstrapKey.DefaultName;

    /// <summary>The version of the CLI, for example <c>1.0.0-a1</c>; the API does not report the server's.</summary>
    public required string CliVersion { get; init; }

    /// <summary>The server address, as <c>whoami</c> shows it.</summary>
    public required string Server { get; init; }

    /// <summary>The profile in use.</summary>
    public required string Profile { get; init; }

    /// <summary>The workspace of the credential, or <see langword="null"/> (left out) when it may not read it.</summary>
    public TenantResponse? Workspace { get; init; }

    /// <summary>The setup steps and how many are done.</summary>
    public required StatusSetup Setup { get; init; }

    /// <summary>The health checks, in order: domains, API keys, webhooks, abuse.</summary>
    public required IReadOnlyList<StatusItem> Health { get; init; }

    /// <summary>
    /// Whether any setup step or health check is <c>attention</c>, <c>failed</c> or <c>unknown</c>. The
    /// command still exits 0: the report was produced.
    /// </summary>
    public required bool NeedsAttention { get; init; }

    /// <summary>
    /// How the session signs in: <c>api_key</c>, or <c>oidc</c> for a token session (single sign-on), whose items are
    /// worded for a role and a sign-in instead of a key.
    /// </summary>
    public string SignIn { get; init; } = ProfileSettings.ApiKeySignIn;

    /// <summary>Builds the report from what was read.</summary>
    /// <param name="cliVersion">The version of the CLI.</param>
    /// <param name="server">The server address, formatted.</param>
    /// <param name="profile">The profile name.</param>
    /// <param name="snapshot">What was read, with the health checks.</param>
    /// <param name="now">The current instant.</param>
    /// <param name="zone">The zone times are shown in.</param>
    /// <param name="credential">
    /// The credential of the session. For <see cref="CredentialKind.Token"/> the items are adapted after they are built
    /// (<see cref="ForCredential"/>), and <see cref="NeedsAttention"/> is computed afterwards.
    /// </param>
    /// <returns>The report.</returns>
    public static StatusReport Create(
        string cliVersion,
        string server,
        string profile,
        WorkspaceSnapshot snapshot,
        DateTimeOffset now,
        TimeZoneInfo zone,
        CredentialKind credential = CredentialKind.ApiKey)
    {
        ArgumentNullException.ThrowIfNull(cliVersion);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(zone);

        IReadOnlyList<StatusItem> steps = [.. SetupChecklist.Build(snapshot, zone).Select(item => ForCredential(item, credential))];
        IReadOnlyList<StatusItem> health = [.. HealthChecks.Build(snapshot, now, zone).Select(item => ForCredential(item, credential))];
        return new StatusReport
        {
            CliVersion = cliVersion,
            Server = server,
            Profile = profile,
            Workspace = snapshot.Tenant.Value,
            Setup = new StatusSetup(SetupChecklist.CountDone(steps), SetupChecklist.Total, steps),
            Health = health,
            NeedsAttention = steps.Concat(health).Any(item => StatusItemView.NeedsAttention(item.State)),
            SignIn = credential == CredentialKind.Token ? ProfileSettings.OidcSignIn : ProfileSettings.ApiKeySignIn,
        };
    }

    /// <summary>
    /// An item worded for the credential of the session. For an API key the item is returned as it is. For a token
    /// session, the texts that name a key or a scope are told about the sign-in and the role
    /// (<see cref="StatusItemWording.ForCredential"/>); every owner key expiring soon is attention, not a failure,
    /// because owners who sign in with single sign-on still manage keys; and the bootstrap key only needs revoking,
    /// as such an owner needs no owner key of its own.
    /// </summary>
    /// <param name="item">The item as built for an API key.</param>
    /// <param name="credential">The credential of the session.</param>
    /// <returns>The item for the session.</returns>
    internal static StatusItem ForCredential(StatusItem item, CredentialKind credential)
    {
        ArgumentNullException.ThrowIfNull(item);

        StatusItem worded = StatusItemWording.ForCredential(item, credential);
        if (credential != CredentialKind.Token || !string.Equals(worded.Id, HealthChecks.ApiKeysId, StringComparison.Ordinal))
        {
            return worded;
        }

        if (worded.State == StatusState.Failed && worded.Summary.EndsWith(NobodyManagesKeys, StringComparison.Ordinal))
        {
            return worded with
            {
                Summary = worded.Summary[..^NobodyManagesKeys.Length] + OnlySingleSignOnManagesKeys,
                State = StatusState.Attention,
            };
        }

        return string.Equals(worded.Summary, BootstrapKeyText, StringComparison.Ordinal)
            ? worded with { Next = RevokeBootstrapCommand, Then = null }
            : worded;
    }
}
