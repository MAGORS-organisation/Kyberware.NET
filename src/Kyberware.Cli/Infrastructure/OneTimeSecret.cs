using System.Globalization;
using System.Text.RegularExpressions;

using Kyberware.Cli.Http;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The secret of a newly created API key, SDK key or webhook, which the server shows only once: how it is
/// printed, and the failures of a create request that did not bring it back.
/// </summary>
/// <remarks>
/// The secret is printed once, on standard output in the table format or in the documented document
/// of the machine formats. It never goes to standard error, a <c>--verbose</c> line, an error,
/// <c>config.json</c> or a credential store.
/// </remarks>
internal static partial class OneTimeSecret
{
    /// <summary>The warning after the secret line of the table format.</summary>
    public const string CopyWarning = "Copy the key now: Kyberware shows it only this once and keeps only a hash of it.";

    /// <summary>The label of the secret line.</summary>
    public const string Label = "Key";

    /// <summary>The label of the secret line of a new webhook.</summary>
    public const string SigningSecretLabel = "Signing secret";

    /// <summary>
    /// The warning after the signing secret of a new webhook. The server keeps the secret to sign the deliveries, so
    /// it does not say that only a hash is kept.
    /// </summary>
    public const string SigningSecretWarning = "Copy the signing secret now: Kyberware shows it only this once.";

    /// <summary>The <c>reason</c> of the idempotency conflict a retry gets once the first attempt created the key.</summary>
    internal const string OneTimeSecretReason = "one_time_secret";

    /// <summary>
    /// Prints a new key secret in the table format: one unbroken line <c>  Key  &lt;secret&gt;</c>, then
    /// <see cref="CopyWarning"/>. The machine formats print nothing here; their document carries it.
    /// </summary>
    /// <param name="output">The output of the command.</param>
    /// <param name="secret">The secret.</param>
    public static void Write(IOutputWriter output, string secret) => Write(output, secret, Label, CopyWarning);

    /// <summary>
    /// Prints a new secret in the table format: one unbroken line <c>  &lt;label&gt;  &lt;secret&gt;</c>, then
    /// the warning. The machine formats print nothing here; their document carries it.
    /// </summary>
    /// <param name="output">The output of the command.</param>
    /// <param name="secret">The secret.</param>
    /// <param name="label">The label of the line, for example <see cref="SigningSecretLabel"/>.</param>
    /// <param name="copyWarning">The warning after the line, for example <see cref="SigningSecretWarning"/>.</param>
    public static void Write(IOutputWriter output, string secret, string label, string copyWarning)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(copyWarning);
        if (output.Format != OutputFormat.Table)
        {
            return;
        }

        output.WriteCopyable(null, [(label, secret)]);
        output.Warning(copyWarning);
    }

    /// <summary>
    /// Whether a create request failed because an earlier attempt with the same idempotency key already
    /// created the key: 409, problem type <see cref="ProblemCodes.IdempotencyConflict"/>, reason
    /// <c>one_time_secret</c>.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <returns><see langword="true"/> when the key exists but its secret is lost.</returns>
    public static bool IsLost(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception.StatusCode == 409
            && string.Equals(exception.Problem?.Type, ProblemCodes.IdempotencyConflict, StringComparison.Ordinal)
            && string.Equals(exception.Problem?.GetExtensionString("reason"), OneTimeSecretReason, StringComparison.Ordinal);
    }

    /// <summary>
    /// The public prefix of the key the earlier attempt created (<c>issued_prefix</c>), when the
    /// server named one in the form of a key prefix.
    /// </summary>
    /// <param name="exception">The failure <see cref="IsLost"/> recognized.</param>
    /// <returns>The prefix, or <see langword="null"/>.</returns>
    public static string? IssuedPrefix(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        string? prefix = exception.Problem?.GetExtensionString("issued_prefix");
        return prefix is not null && PrefixPattern().IsMatch(prefix) ? prefix : null;
    }

    /// <summary>
    /// How to name the key the earlier attempt created in a command: its prefix
    /// (<see cref="IssuedPrefix"/>), else its id (<c>issued_id</c>, a GUID, formatted <c>D</c>).
    /// </summary>
    /// <param name="exception">The failure <see cref="IsLost"/> recognized.</param>
    /// <returns>The prefix or the id, or <see langword="null"/> when the server named neither in a usable form.</returns>
    public static string? IssuedReference(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (IssuedPrefix(exception) is { } prefix)
        {
            return prefix;
        }

        string? id = exception.Problem?.GetExtensionString("issued_id");
        return id is not null && Guid.TryParse(id, out Guid parsed) ? parsed.ToString("D", CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// The failure for a key that was created while the answer that carried its secret was lost: the
    /// key exists, and its secret cannot be shown again.
    /// </summary>
    /// <param name="exception">The failure <see cref="IsLost"/> recognized.</param>
    /// <param name="what">The key in a sentence, for example <c>The API key</c> or <c>The SDK key</c>.</param>
    /// <param name="revokeCommand">The command that revokes it, for example <c>kyberware keys revoke AbCd1234</c>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.ServerError"/> and the cause attached.</returns>
    public static CliException Lost(KyberwareApiException exception, string what, string revokeCommand)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(what);
        ArgumentNullException.ThrowIfNull(revokeCommand);

        string message = what + " was created, but the answer that carried its secret was lost on the way, "
            + "and the server shows a secret only once.";
        if (IssuedPrefix(exception) is { } prefix)
        {
            message += " Its prefix is " + prefix + ".";
        }

        return new CliException(
            message,
            ExitCodes.ServerError,
            "Revoke it with `" + revokeCommand + "` and create a new one.",
            exception);
    }

    /// <summary>
    /// The failure for a key create request that ended without a readable answer and without an HTTP error:
    /// no answer after the retries, an answer that could not be read, or Ctrl+C while it was under
    /// way. The key may exist without its secret having reached the user, so the hint says how to find
    /// and revoke it.
    /// </summary>
    /// <param name="exception">The failure, as for <see cref="MaybeCreated(Exception, string, string, string)"/>.</param>
    /// <param name="listCommand">The command that lists the keys, for example <c>kyberware keys list</c>.</param>
    /// <param name="revokeCommand">The command that revokes one, for example <c>kyberware keys revoke &lt;prefix&gt;</c>.</param>
    /// <returns>The failure, with the cause attached.</returns>
    public static CliException MaybeCreated(Exception exception, string listCommand, string revokeCommand) =>
        MaybeCreated(exception, "key", listCommand, revokeCommand);

    /// <summary>
    /// The failure for a create request that ended without a readable answer and without an answer that shows
    /// the server did nothing: no answer after the retries, an answer that could not be read, a gateway answer
    /// (502 or 504), or Ctrl+C while it was under way. The object may exist without its secret having reached the
    /// user, so the hint says how to find and remove it.
    /// </summary>
    /// <param name="exception">
    /// The failure: a <see cref="CliException"/> keeps its message and exit code; an
    /// <see cref="OperationCanceledException"/> becomes <c>The command was cancelled.</c> with exit code
    /// <see cref="ExitCodes.Cancelled"/>; a 502 or 504 keeps its translated message and exit code. A redirect,
    /// which never reached the server, and a failure marked <see cref="CliException.RequestNotSent"/>, before which
    /// nothing was processed, are returned as they are; any other HTTP error answer, which created nothing, is
    /// translated with its own hint.
    /// </param>
    /// <param name="thing">What was created, in a sentence, for example <c>webhook</c>.</param>
    /// <param name="listCommand">The command that lists them, for example <c>kyberware webhooks list</c>.</param>
    /// <param name="removeCommand">The command that removes one, for example <c>kyberware webhooks remove &lt;webhook&gt;</c>.</param>
    /// <returns>The failure, with the cause attached.</returns>
    public static CliException MaybeCreated(Exception exception, string thing, string listCommand, string removeCommand)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentException.ThrowIfNullOrWhiteSpace(thing);
        ArgumentNullException.ThrowIfNull(listCommand);
        ArgumentNullException.ThrowIfNull(removeCommand);

        string hint = "A " + thing + " may have been created without its secret reaching you; `" + listCommand
            + "` shows it, and `" + removeCommand + "` removes it.";
        switch (exception)
        {
            case CliException { IsRedirect: true } redirect:
                return redirect;

            case CliException { RequestNotSent: true } notSent:
                return notSent;

            case CliException failure:
                return new CliException(failure.Message, failure.ExitCode, hint, failure);

            // A gateway answered instead of the server, which may have acted on the request meanwhile.
            case KyberwareApiException { StatusCode: 502 or 504 } gateway:
                CliError unknown = ProblemTranslator.Translate(gateway);
                return new CliException(unknown.Message, unknown.ExitCode, hint, gateway);

            case KyberwareApiException answered:
                CliError error = ProblemTranslator.Translate(answered);
                return new CliException(error.Message, error.ExitCode, error.Hint, answered);

            case OperationCanceledException:
                return new CliException("The command was cancelled.", ExitCodes.Cancelled, hint, exception);

            default:
                return new CliException(
                    "The request did not complete, so it is not known whether the " + thing + " was created.",
                    ExitCodes.ServerError,
                    hint,
                    exception);
        }
    }

    /// <summary>A key prefix as the server issues it: eight ASCII letters and digits.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"^[A-Za-z0-9]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PrefixPattern();
}
