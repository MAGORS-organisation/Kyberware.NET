using System.Globalization;
using System.Text.RegularExpressions;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// Reads the inputs of the operator's abuse commands before anything is sent: the <c>&lt;report&gt;</c> of
/// <c>decide</c>, its <c>--note</c>, the <c>&lt;link-id&gt;</c> and <c>--reason</c> of <c>quarantine</c> and
/// <c>release</c>. Each failure is a usage error (exit code <see cref="ExitCodes.Usage"/>), so it is reported
/// before the profile is resolved. Lengths are counted after trimming, in UTF-16 code units, as the server
/// counts them.
/// </summary>
internal static partial class AbuseInputs
{
    /// <summary>The most characters a decision's statement of reasons may have.</summary>
    public const int MaxNoteLength = 4000;

    /// <summary>The most characters a quarantine or release reason may have.</summary>
    public const int MaxReasonLength = 1000;

    /// <summary>The message for a <c>&lt;report&gt;</c> that is neither an id nor a short form.</summary>
    internal const string ReportInvalid = "Name the abuse report by its id or at least the last 8 characters of it.";

    /// <summary>The message when <c>--note</c> is missing or blank.</summary>
    internal const string NoteMissing = "Give the reasons with --note: what was decided and why.";

    /// <summary>The message when the <c>--reason</c> of a quarantine is missing or blank.</summary>
    internal const string QuarantineReasonMissing = "Give the reason with --reason: why the link is withdrawn.";

    /// <summary>The message when the <c>--reason</c> of a release is missing or blank.</summary>
    internal const string ReleaseReasonMissing = "Give the reason with --reason: why the quarantine is lifted.";

    /// <summary>The hint of a <c>&lt;link-id&gt;</c> that is not a link id.</summary>
    internal const string LinkIdHint =
        "`kyberware abuse queue` shows the link id of each report, and `kyberware links get <link>` the id of a link of your own workspace.";

    /// <summary>The hint of a note or reason that holds something shaped like a key.</summary>
    internal const string KeyHint =
        "Remove the key from it. If it is a real key, it is now in your shell history: revoke it if it still works.";

    /// <summary>Reads the <c>&lt;report&gt;</c> argument: a whole id (any form <see cref="Guid.TryParse(string?, out Guid)"/> reads), or a short form.</summary>
    /// <param name="text">The argument as typed.</param>
    /// <returns>The reference, its text trimmed.</returns>
    /// <exception cref="CliException">
    /// The argument is empty, holds anything but hex digits and hyphens, or has fewer than 8 hex digits
    /// (<see cref="ReportInvalid"/>, exit code <see cref="ExitCodes.Usage"/>). The text is never echoed.
    /// </exception>
    public static ReportReference ParseReport(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (Guid.TryParse(trimmed, out Guid id))
        {
            return new ReportReference(id, null, trimmed);
        }

        if (ShortId.IsShortForm(trimmed))
        {
            return new ReportReference(null, trimmed, trimmed);
        }

        throw new CliException(ReportInvalid, ExitCodes.Usage);
    }

    /// <summary>Reads <c>--note</c>: the statement of reasons of a decision, 1 to <see cref="MaxNoteLength"/> characters after trimming.</summary>
    /// <param name="text">The value as typed, or <see langword="null"/> when the option was not given.</param>
    /// <returns>The trimmed note.</returns>
    /// <exception cref="CliException">
    /// The note is missing or blank, too long, or holds something shaped like a key (exit code
    /// <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static string ParseNote(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new CliException(NoteMissing, ExitCodes.Usage);
        }

        string note = text.Trim();
        EnsureLength(note, "--note", MaxNoteLength);
        EnsureNoKey(note, "note");
        return note;
    }

    /// <summary>Reads <c>--reason</c> of a quarantine or release: 1 to <see cref="MaxReasonLength"/> characters after trimming.</summary>
    /// <param name="text">The value as typed, or <see langword="null"/> when the option was not given.</param>
    /// <param name="lifting"><see langword="true"/> for a release, whose missing reason is worded for lifting a quarantine.</param>
    /// <returns>The trimmed reason.</returns>
    /// <exception cref="CliException">
    /// The reason is missing or blank, too long, or holds something shaped like a key (exit code
    /// <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static string ParseReason(string? text, bool lifting)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new CliException(lifting ? ReleaseReasonMissing : QuarantineReasonMissing, ExitCodes.Usage);
        }

        string reason = text.Trim();
        EnsureLength(reason, "--reason", MaxReasonLength);
        EnsureNoKey(reason, "reason");
        return reason;
    }

    /// <summary>
    /// Reads the <c>&lt;link-id&gt;</c> argument: trimmed, 1 to 19 ASCII digits whose value is a positive
    /// 64-bit integer, the way the server's operator routes read it (leading zeros are allowed and dropped).
    /// </summary>
    /// <param name="text">The argument as typed.</param>
    /// <returns>The link id; its invariant decimal form is the canonical one the command sends and shows.</returns>
    /// <exception cref="CliException">
    /// The argument is not such a number (exit code <see cref="ExitCodes.Usage"/>, the value echoed redacted, with
    /// <see cref="LinkIdHint"/>).
    /// </exception>
    public static long ParseLinkId(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (LinkIdPattern().IsMatch(trimmed)
            && long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            && id > 0)
        {
            return id;
        }

        throw new CliException(
            "\"" + TerminalText.Reveal(ApiKeyShape.RedactKeys(trimmed)) + "\" is not a link id. A link id is a number such as 7319422148110589953.",
            ExitCodes.Usage,
            LinkIdHint);
    }

    /// <summary>
    /// Refuses a note or reason that holds something <see cref="ApiKeyShape.RedactKeys"/> would redact: the text is
    /// stored for good, audited and shown to the workspace that owns the link.
    /// </summary>
    /// <param name="text">The trimmed text.</param>
    /// <param name="what"><c>note</c> or <c>reason</c>.</param>
    /// <exception cref="CliException">
    /// <c>The &lt;what&gt; contains something that looks like a Kyberware key, so it was not sent.</c> with
    /// <see cref="KeyHint"/> (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static void EnsureNoKey(string text, string what)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(what);

        if (!string.Equals(ApiKeyShape.RedactKeys(text), text, StringComparison.Ordinal))
        {
            throw new CliException(
                "The " + what + " contains something that looks like a Kyberware key, so it was not sent.",
                ExitCodes.Usage,
                KeyHint);
        }
    }

    /// <summary>Refuses a text longer than the server accepts.</summary>
    /// <param name="text">The trimmed text.</param>
    /// <param name="option">The option, for example <c>--note</c>.</param>
    /// <param name="maximum">The most characters the server accepts.</param>
    /// <exception cref="CliException">
    /// <c>&lt;option&gt; may have at most &lt;maximum&gt; characters; this one has &lt;n&gt;.</c> (exit code
    /// <see cref="ExitCodes.Usage"/>).
    /// </exception>
    private static void EnsureLength(string text, string option, int maximum)
    {
        if (text.Length > maximum)
        {
            throw new CliException(
                option + " may have at most " + maximum.ToString(CultureInfo.InvariantCulture) + " characters; this one has "
                    + DisplayFormat.Count(text.Length) + ".",
                ExitCodes.Usage);
        }
    }

    /// <summary>A link id as the operator routes accept it: 1 to 19 ASCII digits, nothing else.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("^[0-9]{1,19}$", RegexOptions.CultureInvariant)]
    private static partial Regex LinkIdPattern();
}
