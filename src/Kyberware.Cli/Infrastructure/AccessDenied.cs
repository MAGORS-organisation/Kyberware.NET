namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The failures for a 403 answer, one per purpose of a command: what the key in use may not do and
/// which role and scopes that needs. A command picks the factory that matches its purpose, also for
/// the lookups it makes on the way, and passes the refusal as the cause, so <c>--verbose</c> shows the
/// request line.
/// </summary>
/// <remarks>
/// <para>
/// The factories have the shape of the resolvers' forbidden callback
/// (<c>Func&lt;Exception?, CliException&gt;</c>), so a method group such as <see cref="ReadDomains"/>
/// can be passed to them.
/// </para>
/// <para>
/// Every factory builds an <see cref="AccessRequirement"/> and puts it on <see cref="CliException.Access"/>. The
/// message speaks of an API key; in a token session, whose caller has a role and no scopes,
/// <see cref="CommandRunner"/> replaces message and hint with <see cref="ForToken"/>, which
/// <c>AccessDenied.Token.cs</c> words.
/// </para>
/// </remarks>
internal static partial class AccessDenied
{
    /// <summary>The hint of every refusal.</summary>
    public const string Hint = "`kyberware whoami` shows the key in use.";

    /// <summary>
    /// The wording a test put in place of <see cref="DescribeForToken"/> and <see cref="DescribeTokenStatus"/> for
    /// its own asynchronous flow (<see cref="ReplaceTokenWording"/>); <see langword="null"/> everywhere else.
    /// </summary>
    private static readonly AsyncLocal<TokenWording?> s_testWording = new();

    /// <summary>The refusal of an action, worded for an API key.</summary>
    /// <param name="access">What the action needs.</param>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>
    /// The failure: <c>This API key may not &lt;action&gt;: that needs &lt;key needs&gt;.</c>, the hint
    /// <see cref="Hint"/> after the requirement's alternative when it has one, exit code
    /// <see cref="ExitCodes.Unauthorized"/>, the cause as the inner exception and <see cref="CliException.Access"/> set.
    /// </returns>
    public static CliException For(AccessRequirement access, Exception? cause)
    {
        ArgumentNullException.ThrowIfNull(access);
        return new CliException(KeyMessage(access), ExitCodes.Unauthorized, WithAlternative(access, Hint), cause)
        {
            Access = access,
        };
    }

    /// <summary>The message and hint of a refusal in a token session, whose caller has a role and no scopes.</summary>
    /// <param name="access">What the action needs.</param>
    /// <returns>
    /// The API key message and hint of <see cref="For"/>, unless <see cref="DescribeForToken"/> words them for the
    /// token session. Either way the requirement's alternative stands in front of the hint, as for API keys.
    /// </returns>
    public static (string Message, string Hint) ForToken(AccessRequirement access)
    {
        ArgumentNullException.ThrowIfNull(access);

        string message = KeyMessage(access);
        string hint = Hint;
        if (s_testWording.Value is { } test)
        {
            if (test.ForToken is { } replace)
            {
                (message, hint) = replace(access);
            }
        }
        else
        {
            DescribeForToken(access, ref message, ref hint);
        }

        return (message, WithAlternative(access, hint));
    }

    /// <summary>
    /// The message and hint of a 401 or 403 answer in a token session when no factory named what was refused, for
    /// example a generic 403 or a refused sign-in token.
    /// </summary>
    /// <param name="status">The HTTP status, 401 or 403.</param>
    /// <param name="profileFlag">
    /// <c> --profile &lt;name&gt;</c> when <c>--profile</c> or <c>KYBERWARE_PROFILE</c> chose the profile, else an
    /// empty string, for a hint that names <c>kyberware login</c>.
    /// </param>
    /// <returns>
    /// The wording of <see cref="DescribeTokenStatus"/>, or <see langword="null"/> when it gives none (a message
    /// and a hint are both needed); the caller then keeps the texts it has.
    /// </returns>
    public static (string Message, string Hint)? ForTokenStatus(int status, string profileFlag)
    {
        ArgumentNullException.ThrowIfNull(profileFlag);

        if (s_testWording.Value is { } test)
        {
            return test.ForTokenStatus?.Invoke(status, profileFlag);
        }

        string? message = null;
        string? hint = null;
        DescribeTokenStatus(status, profileFlag, ref message, ref hint);
        return message is null || hint is null ? null : (message, hint);
    }

    /// <summary>
    /// Puts other token wording in place of <see cref="DescribeForToken"/> and <see cref="DescribeTokenStatus"/>
    /// for the code that runs in the caller's asynchronous flow until the scope is disposed, so tests can check
    /// the plumbing of token sessions apart from the texts. Other flows, such as tests running in parallel, keep
    /// the real wording. Not used outside tests.
    /// </summary>
    /// <param name="forToken">
    /// The message and hint <see cref="ForToken"/> uses before the alternative is added, or <see langword="null"/>
    /// for the API key texts.
    /// </param>
    /// <param name="forTokenStatus">
    /// What <see cref="ForTokenStatus"/> returns, or <see langword="null"/> for <see langword="null"/> always.
    /// </param>
    /// <returns>The scope; disposing it restores the wording that was in place before.</returns>
    internal static IDisposable ReplaceTokenWording(
        Func<AccessRequirement, (string Message, string Hint)>? forToken,
        Func<int, string, (string Message, string Hint)?>? forTokenStatus)
    {
        TokenWordingScope scope = new(s_testWording.Value);
        s_testWording.Value = new TokenWording(forToken, forTokenStatus);
        return scope;
    }

    /// <summary>The key may not read domains.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ReadDomains(Exception? cause) =>
        For(new AccessRequirement("read domains", "a key with the domains:read scope", AccessRequirement.Viewer), cause);

    /// <summary>The key may not change or check domains.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ChangeDomains(Exception? cause) =>
        For(
            new AccessRequirement(
                "change or check domains",
                "an admin or owner key with the domains:read and domains:write scopes",
                AccessRequirement.Admin),
            cause);

    /// <summary>The key may not read apps.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ReadApps(Exception? cause) =>
        For(new AccessRequirement("read apps", "a key with the apps:read scope", AccessRequirement.Viewer), cause);

    /// <summary>The key may not change apps or their SDK keys.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ChangeApps(Exception? cause) =>
        For(
            new AccessRequirement(
                "change apps or their SDK keys",
                "an admin or owner key with the apps:read and apps:write scopes",
                AccessRequirement.Admin),
            cause);

    /// <summary>The key may not list API keys.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ListKeys(Exception? cause) =>
        For(new AccessRequirement("list API keys", "an admin or owner key with the keys:read scope", AccessRequirement.Admin), cause);

    /// <summary>The key may not create API keys.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException CreateKeys(Exception? cause) =>
        For(new AccessRequirement("create API keys", "an owner key with the keys:write scope", AccessRequirement.Owner), cause);

    /// <summary>The key may not revoke API keys.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException RevokeKeys(Exception? cause) =>
        For(
            new AccessRequirement("revoke API keys", "an owner key with the keys:read and keys:write scopes", AccessRequirement.Owner),
            cause);

    /// <summary>The key may not read links.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ReadLinks(Exception? cause) =>
        For(new AccessRequirement("read links", "a key with the links:read scope", AccessRequirement.Viewer), cause);

    /// <summary>The key may not create links.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException CreateLinks(Exception? cause) =>
        For(
            new AccessRequirement("create links", "an editor, admin or owner key with the links:write scope", AccessRequirement.Editor),
            cause);

    /// <summary>The key may not read webhooks or their deliveries.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ReadWebhooks(Exception? cause) =>
        For(
            new AccessRequirement(
                "read webhooks or their deliveries",
                "an admin or owner key with the keys:read scope",
                AccessRequirement.Admin),
            cause);

    /// <summary>The key may not add, remove, test or replay webhooks.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ChangeWebhooks(Exception? cause) =>
        For(
            new AccessRequirement(
                "add, remove, test or replay webhooks",
                "an owner key with the keys:read and keys:write scopes",
                AccessRequirement.Owner),
            cause);

    /// <summary>The key may not read statistics.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ReadAnalytics(Exception? cause) =>
        For(new AccessRequirement("read statistics", "a key with the analytics:read scope", AccessRequirement.Viewer), cause);

    /// <summary>The key may not read abuse reports.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ReadAbuseReports(Exception? cause) =>
        For(new AccessRequirement("read abuse reports", "a key with the links:read scope", AccessRequirement.Viewer), cause);

    /// <summary>The key may not read the workspace.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ReadWorkspace(Exception? cause) =>
        For(new AccessRequirement("read the workspace", "a key with the tenants:read scope", AccessRequirement.Viewer), cause);

    /// <summary>The key may not change the name or the consent mode of its own workspace.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ChangeWorkspace(Exception? cause) =>
        For(
            new AccessRequirement(
                "change the workspace",
                "an owner key with the tenants:read and tenants:write scopes",
                AccessRequirement.Owner),
            cause);

    /// <summary>The key may not export the workspace.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException ExportWorkspace(Exception? cause) =>
        For(new AccessRequirement("export the workspace", "an owner key with the keys:write scope", AccessRequirement.Owner), cause);

    /// <summary>The key may not erase install data.</summary>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException EraseInstallData(Exception? cause) =>
        For(new AccessRequirement("erase install data", "an owner key with the keys:write scope", AccessRequirement.Owner), cause);

    /// <summary>
    /// Only the instance operator may do this: the owner of the workspace that operates this Kyberware server.
    /// </summary>
    /// <param name="action">
    /// What the caller may not do, one of the fixed actions of the operator-only commands, for example
    /// <c>list workspaces</c>.
    /// </param>
    /// <param name="cause">The refusal, usually a <see cref="Http.KyberwareApiException"/>, or <see langword="null"/>.</param>
    /// <param name="alternative">
    /// A sentence that names the command a workspace owner likely wanted, in backticks, which the hint puts first;
    /// <see langword="null"/> for none.
    /// </param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    public static CliException InstanceOperator(string action, Exception? cause, string? alternative = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        return For(
            new AccessRequirement(
                action,
                "an owner key with the tenants:write scope in the workspace that operates this Kyberware server",
                AccessRequirement.Owner,
                InstanceOperator: true,
                Alternative: alternative),
            cause);
    }

    /// <summary>Words the refusal of a token session; implemented in <c>AccessDenied.Token.cs</c>.</summary>
    /// <param name="access">What the action needs.</param>
    /// <param name="message">The message; the API key message on entry.</param>
    /// <param name="hint">
    /// The hint without the alternative, which <see cref="ForToken"/> puts in front afterwards; <see cref="Hint"/>
    /// on entry.
    /// </param>
    static partial void DescribeForToken(AccessRequirement access, ref string message, ref string hint);

    /// <summary>Words a generic 401 or 403 of a token session; implemented in <c>AccessDenied.Token.cs</c>.</summary>
    /// <param name="status">The HTTP status, 401 or 403.</param>
    /// <param name="profileFlag"><c> --profile &lt;name&gt;</c> or an empty string.</param>
    /// <param name="message">The message; <see langword="null"/> on entry, and left so to keep the caller's texts.</param>
    /// <param name="hint">The hint; <see langword="null"/> on entry.</param>
    static partial void DescribeTokenStatus(int status, string profileFlag, ref string? message, ref string? hint);

    /// <summary>The message of a refusal for an API key.</summary>
    /// <param name="access">What the action needs.</param>
    /// <returns><c>This API key may not &lt;action&gt;: that needs &lt;key needs&gt;.</c></returns>
    private static string KeyMessage(AccessRequirement access) =>
        "This API key may not " + access.Action + ": that needs " + access.KeyNeeds + ".";

    /// <summary>A hint with the requirement's alternative in front of it, when it has one.</summary>
    /// <param name="access">What the action needs.</param>
    /// <param name="hint">The hint.</param>
    /// <returns><c>&lt;alternative&gt; &lt;hint&gt;</c>, or the hint alone.</returns>
    private static string WithAlternative(AccessRequirement access, string hint) =>
        string.IsNullOrWhiteSpace(access.Alternative) ? hint : access.Alternative + " " + hint;

    /// <summary>Token wording that a test put in place of the real one.</summary>
    /// <param name="ForToken">The message and hint of <see cref="AccessDenied.ForToken"/>, or <see langword="null"/>.</param>
    /// <param name="ForTokenStatus">The answer of <see cref="AccessDenied.ForTokenStatus"/>, or <see langword="null"/>.</param>
    private sealed record TokenWording(
        Func<AccessRequirement, (string Message, string Hint)>? ForToken,
        Func<int, string, (string Message, string Hint)?>? ForTokenStatus);

    /// <summary>Restores the token wording that was in place before <see cref="ReplaceTokenWording"/>.</summary>
    /// <param name="previous">The wording to restore.</param>
    private sealed class TokenWordingScope(TokenWording? previous) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => s_testWording.Value = previous;
    }
}
