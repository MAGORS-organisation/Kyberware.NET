using System.Globalization;
using System.Text;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Infrastructure.Editing;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Rules;

/// <summary>
/// The editor loop of <c>kyberware links rules edit</c> without <c>--file</c> (§3.5): the rules are
/// written as YAML to a private temporary file, the user's editor opens it, and the saved file is
/// read, checked and sent. Problems are written into the file and the editor opens again, at most
/// <see cref="MaxAttempts"/> times.
/// </summary>
/// <remarks>
/// <para>
/// While the editor runs, Ctrl+C belongs to the editor and the CLI keeps waiting
/// (<see cref="InterruptGate.Suppress"/>). Outside the editor Ctrl+C cancels the command.
/// </para>
/// <para>
/// The temporary file is deleted when the rules were saved or nothing was edited. Whenever the user's
/// edits would otherwise be lost (a refusal, an editor that failed, Ctrl+C, too many attempts) the
/// file is kept and its path printed, with the <c>--file</c> command that applies it.
/// </para>
/// </remarks>
internal sealed class RulesEditSession
{
    /// <summary>The most invalid saves before the session gives up.</summary>
    public const int MaxAttempts = 5;

    /// <summary>The start of the name of the private temporary directory.</summary>
    public const string TempDirectoryPrefix = "kyberware-edit-";

    /// <summary>The second line of the header of a file that is opened again with problems.</summary>
    internal const string ProblemsIntroduction = "The rules were not saved. Fix these problems, then save and close the editor again:";

    /// <summary>The last line of the header of a file that is opened again with problems.</summary>
    internal const string GiveUpLine = "To give up, close the editor without changing anything.";

    /// <summary>The hint for an editor that returned at once without changes.</summary>
    internal const string FastReturnHint =
        "The editor returned at once. If it opens files in an existing window (Windows Notepad does this), close that window "
        + "or set KYBERWARE_EDITOR, for example to \"code --wait\".";

    /// <summary>A run shorter than this without changes suggests an editor that handed the file to another window.</summary>
    private static readonly TimeSpan FastReturn = TimeSpan.FromSeconds(1);

    /// <summary>The context of the invocation.</summary>
    private readonly CliContext _context;

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>The link as resolved before the editor opened.</summary>
    private readonly LinkResponse _link;

    /// <summary>The reference hints repeat.</summary>
    private readonly string _reference;

    /// <summary>The change note sent with the rules.</summary>
    private readonly string _note;

    /// <summary>The name of the temporary file: the link id, never the slug, which can be a Windows device name.</summary>
    private readonly string _fileName;

    /// <summary>The rules on the server the user agreed to save over; the rules read at the start until then.</summary>
    private IReadOnlyList<RoutingRule> _accepted;

    /// <summary>The text the CLI first wrote to the file: the link's rules with the header.</summary>
    private string _original = string.Empty;

    /// <summary>The text the CLI last wrote to the file.</summary>
    private string _lastWritten = string.Empty;

    /// <summary>The full path of the temporary file, once written.</summary>
    private string _path = string.Empty;

    /// <summary>Whether the session decided itself what happens to the file.</summary>
    private bool _settled;

    /// <summary>Creates a session.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="link">The link as resolved.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <param name="note">The change note.</param>
    private RulesEditSession(CliContext context, KyberwareApiClient api, LinkResponse link, string reference, string note)
    {
        _context = context;
        _api = api;
        _link = link;
        _reference = reference;
        _note = note;
        _accepted = link.RoutingRules;
        _fileName = FileName(link.Id);
    }

    /// <summary>Edits the rules of a link in the user's editor.</summary>
    /// <param name="context">The context of the invocation; standard input and output are a terminal.</param>
    /// <param name="api">The API client.</param>
    /// <param name="link">The link as resolved.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <param name="note">The change note.</param>
    /// <param name="cancellationToken">Cancels the command; never the wait for the editor.</param>
    /// <returns>
    /// <see cref="ExitCodes.Success"/> when the rules were saved or nothing changed;
    /// <see cref="ExitCodes.Cancelled"/> when the editor exited with an error.
    /// </returns>
    /// <exception cref="CliException">
    /// The link is quarantined, the file cannot be read, the rules still have problems, the user declined
    /// to save over a change on the server or to open the editor again, or the server refused the write.
    /// </exception>
    public static async Task<int> RunAsync(
        CliContext context,
        KyberwareApiClient api,
        LinkResponse link,
        string reference,
        string note,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(note);

        LinkGuards.EnsureWritable(link);
        RulesEditSession session = new(context, api, link, reference, note);
        return await session.RunAsync(cancellationToken);
    }

    /// <summary>The header of the file: what the rules are and how the editor applies them.</summary>
    /// <param name="link">The link.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The comment lines, without <c>#</c>.</returns>
    internal static string[] HeaderLines(LinkResponse link, string reference) =>
    [
        FirstHeaderLine(link),
        "Rules are checked from the top and the first one that matches wins.",
        "The last rule has no \"when\": it catches every other client.",
        "Field names are the API's, as in `kyberware links rules show " + reference + " --json`.",
        "Save and close the editor to apply the rules. Close it without changes to cancel.",
    ];

    /// <summary>The first header line: <c>Routing rules of &lt;short&gt; (link &lt;id&gt;, version &lt;v&gt;).</c></summary>
    /// <param name="link">The link.</param>
    /// <returns>The line.</returns>
    internal static string FirstHeaderLine(LinkResponse link) =>
        "Routing rules of " + LinkDisplay.ShortLink(link) + " (link " + link.Id + ", version " + RuleCommands.Number(link.Version) + ").";

    /// <summary>The name of the temporary file of a link: <c>rules-&lt;link id&gt;.yaml</c>.</summary>
    /// <param name="linkId">The link id, a decimal string.</param>
    /// <returns>The file name, with every character of the id that is not an ASCII letter or digit left out.</returns>
    internal static string FileName(string linkId)
    {
        ArgumentNullException.ThrowIfNull(linkId);

        string safe = new(linkId.Where(char.IsAsciiLetterOrDigit).ToArray());
        return "rules-" + (safe.Length == 0 ? "link" : safe) + ".yaml";
    }

    /// <summary>
    /// The text the user saved without the leading block of lines that are blank or comments, the
    /// header the CLI wrote, and the number of lines left out.
    /// </summary>
    /// <param name="text">The text of the file.</param>
    /// <returns>The body and the number of lines removed from its start.</returns>
    internal static (string Body, int Removed) StripLeadingComments(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int removed = 0;
        while (removed < lines.Length && IsBlankOrComment(lines[removed]))
        {
            removed++;
        }

        return (string.Join('\n', lines, removed, lines.Length - removed), removed);
    }

    /// <summary>
    /// Builds the text of a file opened again with problems: the first header line, the problems with
    /// line numbers that match this text, and the user's text without its leading comments.
    /// </summary>
    /// <param name="firstHeaderLine">The first line of the original header.</param>
    /// <param name="text">The text the user saved.</param>
    /// <param name="problems">The problems, with line numbers of <paramref name="text"/>.</param>
    /// <param name="rules">The rules, for their ids, or <see langword="null"/> when they could not be read.</param>
    /// <returns>The new text and the problems formatted with the line numbers of the new text.</returns>
    internal static (string Text, List<string> Problems) Reopened(
        string firstHeaderLine,
        string text,
        IReadOnlyList<RuleProblem> problems,
        IReadOnlyList<RoutingRule>? rules)
    {
        ArgumentNullException.ThrowIfNull(firstHeaderLine);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(problems);

        (string body, int removed) = StripLeadingComments(text);

        // One header line each: the first line, the introduction, every problem and the last line.
        int headerLines = 3 + problems.Count;
        int offset = headerLines - removed;
        List<string> formatted = [.. problems.Select(problem => RuleProblemFormatter.Format(problem, rules, offset))];

        StringBuilder builder = new();
        AppendComment(builder, firstHeaderLine);
        AppendComment(builder, ProblemsIntroduction);
        foreach (string problem in formatted)
        {
            AppendComment(builder, "  " + StatusSymbols.Error + " " + problem);
        }

        AppendComment(builder, GiveUpLine);
        builder.Append(body);
        return (builder.ToString(), formatted);
    }

    /// <summary>Whether two texts are the same after <c>\r\n</c> became <c>\n</c> and trailing white space was removed.</summary>
    /// <param name="left">One text.</param>
    /// <param name="right">The other text.</param>
    /// <returns><see langword="true"/> for the same text.</returns>
    internal static bool SameText(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);

    /// <summary>Runs the session.</summary>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        IExternalEditor editor = _context.CreateEditor();
        using PrivateTempDirectory temp = PrivateTempDirectory.Create(_context.CreateTempDirectory, TempDirectoryPrefix);
        try
        {
            _original = RulesYaml.Write(_link.RoutingRules, HeaderLines(_link, _reference));
            _path = await temp.WriteFileAsync(_fileName, _original, cancellationToken);
            _lastWritten = _original;
            return await LoopAsync(editor, temp, cancellationToken);
        }
        finally
        {
            // Ctrl+C outside the editor, or a failure the session did not handle itself: the file is
            // deleted unless it holds edits, which are kept and named.
            if (!_settled && _path.Length > 0 && HoldsEdits())
            {
                temp.Keep();
                _context.Output.Warning("Your edits are kept in " + _path + ".");
            }
        }
    }

    /// <summary>Opens the editor until the rules are saved, nothing changed, or the session stops.</summary>
    /// <param name="editor">The editor.</param>
    /// <param name="temp">The private temporary directory.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> LoopAsync(IExternalEditor editor, PrivateTempDirectory temp, CancellationToken cancellationToken)
    {
        int attempts = 0;
        while (true)
        {
            if (attempts == 0)
            {
                _context.Output.Info("Opening the rules in " + editor.DisplayName + ". Save and close it to apply them.");
            }

            EditorRun run;
            using (_context.Interrupts.Suppress())
            {
                run = await editor.EditAsync(_path, cancellationToken);
            }

            if (run.ExitCode != 0)
            {
                return EditorFailed(run.ExitCode, temp);
            }

            string text = await ReadAsync(temp, cancellationToken);
            if (SameText(text, _lastWritten))
            {
                if (attempts > 0)
                {
                    Settle(temp, keep: true);
                    throw new CliException("The rules still have problems, so nothing was saved.", ExitCodes.InvalidData, FileHint());
                }

                _context.Output.Info("Nothing changed, so nothing was saved.");
                if (run.Elapsed < FastReturn)
                {
                    _context.Output.Info(FastReturnHint);
                }

                return Unchanged(temp);
            }

            RulesParseResult parsed = RulesYaml.Read(text);
            if (parsed.IsEmpty)
            {
                _context.Output.Info("The file was empty, so nothing was saved.");
                return Unchanged(temp);
            }

            List<RuleProblem> problems = [.. parsed.Problems];
            IReadOnlyList<RoutingRule>? rules = parsed.Rules;
            if (rules is not null)
            {
                IReadOnlyList<RuleProblem> found = RulesValidator.Validate(rules, null, parsed.SourceMap);
                problems.AddRange(RuleCommands.Blocking(found));
                if (problems.Count == 0)
                {
                    if (RuleEquality.Same(rules, _link.RoutingRules))
                    {
                        _context.Output.Info("The rules did not change, so nothing was saved.");
                        return Unchanged(temp);
                    }

                    RuleCommands.PrintAdvice(_context, found, rules);
                    IReadOnlyList<RuleProblem>? refused = await SaveAsync(rules, parsed.SourceMap, temp, cancellationToken);
                    if (refused is null)
                    {
                        return ExitCodes.Success;
                    }

                    problems.AddRange(refused);
                }
            }

            attempts++;
            await ReopenAsync(text, problems, rules, temp, cancellationToken);
            if (attempts >= MaxAttempts)
            {
                Settle(temp, keep: true);
                throw new CliException("Too many attempts; nothing was saved.", ExitCodes.InvalidData, FileHint());
            }

            bool again = _context.AssumeYes
                || await _context.Prompt.ConfirmAsync("Open the editor again to fix them?", defaultAnswer: true, cancellationToken);
            if (!again)
            {
                Settle(temp, keep: true);
                throw new CliException("The rules have problems, so nothing was saved.", ExitCodes.InvalidData, FileHint());
            }
        }
    }

    /// <summary>
    /// Saves the rules after checking that nobody changed the link's rules meanwhile (or the user agreed
    /// to save over that change).
    /// </summary>
    /// <param name="rules">The rules the user saved.</param>
    /// <param name="map">Where the rules are in the file, for the server's problems.</param>
    /// <param name="temp">The private temporary directory.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns><see langword="null"/> when saved; the server's rule problems when it refused the rules.</returns>
    private async Task<IReadOnlyList<RuleProblem>?> SaveAsync(
        IReadOnlyList<RoutingRule> rules,
        RulesSourceMap map,
        PrivateTempDirectory temp,
        CancellationToken cancellationToken)
    {
        LinkResponse fresh = await _api.GetAsync<LinkResponse>(LinkApi.Link(_link.Id), null, cancellationToken);
        if (!RuleEquality.Same(fresh.RoutingRules, _accepted))
        {
            string question = "The rules of " + LinkDisplay.ShortLink(fresh) + " were changed on the server while you edited them (now version "
                + RuleCommands.Number(fresh.Version) + "). Save yours over them?";
            bool overwrite = _context.AssumeYes
                || await _context.Prompt.ConfirmAsync(question, defaultAnswer: false, cancellationToken);
            if (!overwrite)
            {
                Settle(temp, keep: true);
                throw new CliException(
                    "Nothing was saved.",
                    ExitCodes.InvalidData,
                    "Your edits are in " + _path + ". Compare with `kyberware links rules show " + _reference
                        + "`, then apply them with `kyberware links rules edit " + _reference + " --file " + LocalFiles.CommandLinePath(_path) + "`.");
            }

            _accepted = fresh.RoutingRules;
        }

        LinkUpdate update;
        try
        {
            update = await LinkUpdater.PatchAsync(
                _context,
                _api,
                fresh,
                _ => new UpdateLinkRequest { RoutingRules = Change.IfNotNull(rules), ChangeNote = _note },
                readModifyWrite: false,
                retryOnConflict: false,
                _reference,
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.Problem is { } problem && ServerRuleErrors.IsRuleProblem(ex))
        {
            return ServerRuleErrors.FromProblem(problem, map);
        }
        catch (KyberwareApiException ex) when (ServerRuleErrors.TargetHint(ex, _reference) is not null)
        {
            throw RuleCommands.TargetRefused(ex, _reference);
        }

        Settle(temp, keep: false);
        RuleCommands.ReportSaved(_context, update, _reference);
        return null;
    }

    /// <summary>
    /// Writes the file again with the problems in its header and line numbers that match it, and prints
    /// the same problems on standard error.
    /// </summary>
    /// <param name="text">The text the user saved.</param>
    /// <param name="problems">The problems, with line numbers of <paramref name="text"/>.</param>
    /// <param name="rules">The rules, for their ids, or <see langword="null"/>.</param>
    /// <param name="temp">The private temporary directory.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the file is written.</returns>
    private async Task ReopenAsync(
        string text,
        List<RuleProblem> problems,
        IReadOnlyList<RoutingRule>? rules,
        PrivateTempDirectory temp,
        CancellationToken cancellationToken)
    {
        (string reopened, List<string> formatted) = Reopened(FirstHeaderLine(_link), text, RuleProblemFormatter.Sort(problems), rules);
        _path = await temp.WriteFileAsync(_fileName, reopened, cancellationToken);
        _lastWritten = reopened;

        string count = formatted.Count == 1
            ? "1 problem"
            : string.Create(CultureInfo.InvariantCulture, $"{formatted.Count} problems");
        _context.Output.Error(
            new CliError("The rules have " + count + ":\n" + string.Join('\n', formatted), null, ExitCodes.InvalidData),
            verbose: false,
            traceId: null);
    }

    /// <summary>Reads the file the editor saved.</summary>
    /// <param name="temp">The private temporary directory.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The text.</returns>
    /// <exception cref="CliException">
    /// The file is not valid text (exit code <see cref="ExitCodes.InvalidData"/>, the file is kept, with the
    /// <c>--file</c> hint), or it cannot be read.
    /// </exception>
    private async Task<string> ReadAsync(PrivateTempDirectory temp, CancellationToken cancellationToken)
    {
        try
        {
            return await LocalFiles.ReadTextAsync(_path, _context.OpenStandardInput, RuleEditCommand.MaxFileBytes, cancellationToken);
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.InvalidData)
        {
            Settle(temp, keep: true);
            throw new CliException(ex.Message, ExitCodes.InvalidData, FileHint(), ex);
        }
    }

    /// <summary>
    /// Ends the session after the editor exited with an error: nothing is saved, and the file is kept
    /// when it holds edits.
    /// </summary>
    /// <param name="exitCode">The editor's exit code.</param>
    /// <param name="temp">The private temporary directory.</param>
    /// <returns><see cref="ExitCodes.Cancelled"/>.</returns>
    private int EditorFailed(int exitCode, PrivateTempDirectory temp)
    {
        _context.Output.Info("The editor exited with code " + exitCode.ToString(CultureInfo.InvariantCulture) + ", so nothing was saved.");
        bool keep = HoldsEdits();
        Settle(temp, keep);
        if (keep)
        {
            _context.Output.Warning(
                "Your edits are kept in " + _path + ".\nApply them with `kyberware links rules edit " + _reference + " --file " + LocalFiles.CommandLinePath(_path) + "`.");
        }

        return ExitCodes.Cancelled;
    }

    /// <summary>Ends the session without a change: the file is deleted, and the machine formats get the link as it is.</summary>
    /// <param name="temp">The private temporary directory.</param>
    /// <returns><see cref="ExitCodes.Success"/>.</returns>
    private int Unchanged(PrivateTempDirectory temp)
    {
        Settle(temp, keep: false);
        RuleCommands.WriteLink(_context, _link);
        return ExitCodes.Success;
    }

    /// <summary>Records that the session decided what happens to the file.</summary>
    /// <param name="temp">The private temporary directory.</param>
    /// <param name="keep">Whether the file stays after the command.</param>
    private void Settle(PrivateTempDirectory temp, bool keep)
    {
        _settled = true;
        if (keep)
        {
            temp.Keep();
        }
    }

    /// <summary>The hint that names the kept file and the command that applies it, with the path quoted there when it holds white space.</summary>
    /// <returns><c>Your edits are in &lt;path&gt;. Fix them and run `kyberware links rules edit &lt;ref&gt; --file &lt;path&gt;`.</c></returns>
    private string FileHint() =>
        "Your edits are in " + _path + ". Fix them and run `kyberware links rules edit " + _reference + " --file " + LocalFiles.CommandLinePath(_path) + "`.";

    /// <summary>
    /// Whether the file holds edits that would be lost with it: anything but the text first written,
    /// including text that can no longer be read.
    /// </summary>
    /// <returns><see langword="true"/> when the file has to be kept.</returns>
    private bool HoldsEdits()
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(_path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        try
        {
            return !SameText(LocalFiles.Decode(bytes, _path), _original);
        }
        catch (CliException)
        {
            return true;
        }
    }

    /// <summary>Whether a line is blank or a comment.</summary>
    /// <param name="line">The line.</param>
    /// <returns><see langword="true"/> for white space only, or a <c>#</c> after optional white space.</returns>
    private static bool IsBlankOrComment(string line)
    {
        string trimmed = line.TrimStart();
        return trimmed.Length == 0 || trimmed.StartsWith('#', StringComparison.Ordinal);
    }

    /// <summary>Appends one comment line: <c># </c>, the line with control characters replaced, and <c>\n</c>.</summary>
    /// <param name="builder">The text so far.</param>
    /// <param name="line">The line.</param>
    private static void AppendComment(StringBuilder builder, string line) =>
        builder.Append("# ").Append(TerminalText.Sanitize(line)).Append('\n');

    /// <summary>A text with <c>\r\n</c> written as <c>\n</c> and without trailing white space.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The normalized text.</returns>
    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
}
