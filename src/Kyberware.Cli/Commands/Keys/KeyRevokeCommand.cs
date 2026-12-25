using System.CommandLine;

using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Keys;

/// <summary>
/// <c>kyberware keys revoke &lt;key&gt;</c>: revokes an API key after the user typed its name, or its
/// prefix when the question cannot show the name as it is, or with <c>--yes</c>.
/// </summary>
/// <remarks>
/// <para>
/// The key is named by its name, prefix or id (<see cref="ApiKeyLookup"/>), so the
/// <c>kyberware keys revoke root-bootstrap</c> of the bootstrap texts works. The last active owner key
/// that can manage API keys is refused, also with <c>--yes</c>, because nothing restores key management once that key
/// is gone. The server has the same rule for a call with an API key (409); the command checks first, so that it does
/// not ask in vain.
/// </para>
/// <para>
/// A token session (single sign-on) is the exception: its owner manages keys without any key, so the last such key
/// may go, but only after its name is typed in a terminal (<c>--yes</c> does not answer that question, and without a
/// terminal the command stops), and a warning follows. A token session never sends an API key, so no key is its own.
/// </para>
/// <para>
/// Revoking the key the CLI is signed in with, or the one in <c>KYBERWARE_API_KEY</c>, is allowed; the
/// question says so and a warning follows. The command never writes <c>config.json</c> or a credential
/// store: removing a stored key stays with <c>kyberware logout</c>.
/// </para>
/// </remarks>
internal static class KeyRevokeCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Revoke an API key. Asks you to type its name unless --yes is given.";

    /// <summary>The description of the <c>&lt;key&gt;</c> argument.</summary>
    public const string KeyDescription = "The API key: its name, prefix or id.";

    /// <summary>The warning after revoking the key in <c>KYBERWARE_API_KEY</c>.</summary>
    public const string EnvironmentKeyWarning =
        "KYBERWARE_API_KEY holds this key, so the server now refuses it. Set it to another key or unset it.";

    /// <summary>
    /// The refusal, in a token session without a terminal, to revoke the last owner key that can manage API keys.
    /// </summary>
    public const string LastKeyNeedsTerminal =
        "Revoking the last owner key that can manage API keys needs a typed confirmation in a terminal.";

    /// <summary>What typing the name of the last owner key that can manage API keys confirms, after its role.</summary>
    private const string LastKeyConsequence =
        "), the last owner key that can manage API keys; after that only owners who sign in with single sign-on can create or"
        + " revoke API keys, and nothing restores key management if single sign-on stops working (this cannot be undone)";

    /// <summary>How long before the end of key management the remaining owner keys are pointed out.</summary>
    private static readonly TimeSpan ExpiryWarningWindow = TimeSpan.FromDays(14);

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string> key = new("key")
        {
            Description = KeyDescription,
            Arity = ArgumentArity.ExactlyOne,
        };

        Command revoke = new("revoke", Description);
        revoke.Arguments.Add(key);
        revoke.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string reference = parse.GetValue(key) ?? string.Empty;
            return CommandRunner.RunAsync(context, token => RunAsync(context, reference, token), cancellationToken);
        });
        return revoke;
    }

    /// <summary>
    /// Revokes the key. When a whole key was given and nothing was revoked, a warning about the shell
    /// history precedes the result or the error.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The argument: a name, a prefix, a whole key or an id.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, string reference, CancellationToken cancellationToken)
    {
        // An empty argument or part of a key is refused before anything else.
        string text = ApiKeyLookup.Normalize(reference);
        string? wholeKeyPrefix = ApiKeyLookup.WholeKeyPrefix(reference);
        if (wholeKeyPrefix is not null)
        {
            context.Output.Warning(ApiKeyLookup.WholeKeyWarning(wholeKeyPrefix));
        }

        bool settled = false;
        try
        {
            int exit = await RevokeAsync(context, text, wholeKeyPrefix is not null, cancellationToken);
            settled = true;
            return exit;
        }
        finally
        {
            // Every failure after the argument was read leaves the key as it was: a refusal, a key that is
            // not there, a 403, Ctrl+C at the question.
            if (wholeKeyPrefix is not null && !settled)
            {
                context.Output.Warning(ApiKeyLookup.HistoryWarning);
            }
        }
    }

    /// <summary>Finds the key, asks, revokes it and reports.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="text">The argument as <see cref="ApiKeyLookup.Normalize"/> returned it.</param>
    /// <param name="wholeKeyGiven">Whether the argument was a whole key, for the warning of a declined question.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// A declined question prints the shell history warning itself, before the result; every failure
    /// leaves it to the caller.
    /// </remarks>
    private static async Task<int> RevokeAsync(
        CliContext context,
        string text,
        bool wholeKeyGiven,
        CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        ApiKeyLookup lookup = new(api);
        ApiKeyResponse key = await lookup.ResolveAsync(text, cancellationToken);

        DateTimeOffset now = context.Now;
        string quoted = "\"" + KeyColumns.Name(key) + "\"";
        if (key.RevokedAt is not null)
        {
            WriteResult(context, key, revoked: true);
            context.Output.Info("API key " + quoted + " (" + key.Prefix + ") is already revoked.");
            return ExitCodes.Success;
        }

        bool lastCapable = KeyState.CanManageKeys(key, now)
            && !lookup.Keys.Any(other => other.Id != key.Id && KeyState.CanManageKeys(other, now));
        bool tokenSession = context.CredentialKind == CredentialKind.Token;
        if (lastCapable && !tokenSession)
        {
            throw new CliException(
                quoted + " (" + key.Prefix + ") is the last active owner key that can manage API keys; without it nobody can create or"
                    + " revoke keys in this workspace.",
                ExitCodes.InvalidData,
                "Create another owner key first with `kyberware keys create --name <name> --role owner`, sign in with it, then revoke"
                    + " this one.");
        }

        if (lastCapable && !context.Environment.IsInteractive)
        {
            // A token session renews without a terminal, so a script could otherwise drop key management unattended.
            throw new CliException(
                LastKeyNeedsTerminal,
                ExitCodes.Usage,
                "Run `kyberware keys revoke " + key.Prefix + "` in a terminal and type the answer there; --yes does not skip this question.");
        }

        bool own = KeyColumns.IsInUse(key, CredentialKey.PrefixInUse(profile));

        // A name that holds a key is never asked for: the question would print it.
        string name = key.Name ?? string.Empty;
        bool typeable = Confirmation.IsTypeable(name)
            && string.Equals(ApiKeyShape.RedactKeys(name), name, StringComparison.Ordinal);
        string expected = typeable ? name : key.Prefix;
        bool confirmed = lastCapable
            ? await ConfirmLastKeyAsync(context, key, quoted, expected, cancellationToken)
            : await Confirmation.ConfirmByTypingAsync(
                context,
                Question(key, quoted, own, profile.CredentialFromEnvironment),
                expected,
                "Revoking API key " + quoted,
                "revoke",
                cancellationToken);
        if (!confirmed)
        {
            if (wholeKeyGiven)
            {
                context.Output.Warning(ApiKeyLookup.HistoryWarning);
            }

            WriteResult(context, key, revoked: false);
            context.Output.Info("API key " + quoted + " was kept.");
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(HttpMethod.Delete, ApiKeyApi.ApiKey(key.Id), IdempotencyKeys.New(), cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.RevokeKeys(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw new CliException(
                "API key " + quoted + " is no longer there; it may have been revoked meanwhile.",
                ExitCodes.NotFound,
                ApiKeyLookup.ListHint,
                ex);
        }

        WriteResult(context, key, revoked: true);
        context.Output.Success("API key " + quoted + " (" + key.Prefix + ") revoked.");
        if (own)
        {
            context.Output.Warning(profile.CredentialFromEnvironment ? EnvironmentKeyWarning : StoredKeyWarning(profile.Name));
        }

        if (lastCapable)
        {
            context.Output.Warning(
                quoted + " (" + key.Prefix + ") was the last active owner key that can manage API keys. From now on only owners who"
                + " sign in with single sign-on can create or revoke API keys in this workspace; keep single sign-on working, because"
                + " nothing else restores key management.");
        }

        IEnumerable<ApiKeyResponse> remaining = lookup.Keys.Where(other => other.Id != key.Id);
        if (KeyState.OwnerKeysExpiry(remaining, now) is DateTimeOffset end && end <= now + ExpiryWarningWindow)
        {
            context.Output.Warning(
                "Every remaining owner key that can manage API keys expires by " + DisplayFormat.Timestamp(end, context.LocalTimeZone)
                    + ". Create the next one before then: `kyberware keys create --name <name> --role owner --expires-in 90d`.");
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// What typing the name confirms: <c>revoke API key "&lt;name&gt;" (&lt;prefix&gt;, &lt;role&gt;; this
    /// cannot be undone)</c>, naming the key in use when it is that one.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="quoted">Its name in quotes, as <see cref="KeyColumns.Name"/> shows it.</param>
    /// <param name="own">Whether it is the key this invocation sends.</param>
    /// <param name="fromEnvironment">Whether that key comes from <c>KYBERWARE_API_KEY</c>.</param>
    /// <returns>The text after <c>Type &lt;name&gt; to</c>.</returns>
    private static string Question(ApiKeyResponse key, string quoted, bool own, bool fromEnvironment)
    {
        string start = "revoke API key " + quoted + " (" + key.Prefix + ", " + TerminalText.Reveal(key.Role ?? string.Empty);
        if (!own)
        {
            return start + "; this cannot be undone)";
        }

        return start + (fromEnvironment ? "), the key in KYBERWARE_API_KEY" : "), the key this CLI is signed in with")
            + " (this cannot be undone)";
    }

    /// <summary>
    /// Asks, in a token session, for the name of the last owner key that can manage API keys:
    /// <c>Type &lt;expected&gt; to revoke API key "&lt;name&gt;" (&lt;prefix&gt;, &lt;role&gt;), the last owner key …:</c>.
    /// <c>--yes</c> does not answer this question, unlike <see cref="Confirmation.ConfirmByTypingAsync"/>; the caller
    /// has made sure a terminal is there to ask in.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="key">The key.</param>
    /// <param name="quoted">Its name in quotes, as <see cref="KeyColumns.Name"/> shows it.</param>
    /// <param name="expected">What to type: the name, or the prefix when the name cannot be typed as shown.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>
    /// <see langword="true"/> when the answer, trimmed, equals <paramref name="expected"/> ignoring case, as
    /// <see cref="Confirmation.ConfirmByTypingAsync"/> counts it.
    /// </returns>
    private static async Task<bool> ConfirmLastKeyAsync(
        CliContext context,
        ApiKeyResponse key,
        string quoted,
        string expected,
        CancellationToken cancellationToken)
    {
        string what = "revoke API key " + quoted + " (" + key.Prefix + ", " + TerminalText.Reveal(key.Role ?? string.Empty)
            + LastKeyConsequence;
        string answer = await context.Prompt.AskAsync("Type " + expected + " to " + what + ":", cancellationToken);
        return string.Equals(answer.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The warning after revoking the key a profile stores.</summary>
    /// <param name="profileName">The profile.</param>
    /// <returns>The warning, naming <c>kyberware login</c> and <c>kyberware logout</c> for that profile.</returns>
    private static string StoredKeyWarning(string profileName)
    {
        string flag = CliContext.ProfileFlag(profileName);
        return "Profile " + profileName + " signed in with this key, so the server now refuses its commands. Sign in with another key:"
            + " `kyberware login" + flag + "`; `kyberware logout" + flag + "` removes the stored key.";
    }

    /// <summary>
    /// Writes the <see cref="ApiKeyRevokeResult"/> in the machine formats; the table format shows only
    /// the status lines.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="key">The key.</param>
    /// <param name="revoked">Whether it is revoked now.</param>
    private static void WriteResult(CliContext context, ApiKeyResponse key, bool revoked)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new ApiKeyRevokeResult(key.Id, key.Name, key.Prefix, revoked));
        }
    }
}
