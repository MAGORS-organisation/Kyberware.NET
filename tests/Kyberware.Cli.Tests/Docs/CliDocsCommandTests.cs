using System.CommandLine.Parsing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Docs;

/// <summary>
/// Parses every <c>kyberware …</c> command written in the user documentation with the real command tree, so the
/// docs cannot drift from the CLI's commands and options, and checks the anchors other documents link to
/// (part 8 §3.5).
/// </summary>
/// <remarks>
/// Candidates are every line of a fenced block (bash <c>\</c> and PowerShell backtick continuations joined) and
/// every inline code span (with <c>\|</c> unescaped in table rows). A candidate is a command when it starts with
/// <c>kyberware </c> after an optional <c>$ </c>, <c>PS&gt; </c>, <c>sudo </c> or <c>(</c>. Placeholders such as
/// <c>&lt;link&gt;</c> get a value, the command is cut at the first shell operator, split with shell quoting and
/// parsed as <see cref="CliApplication.RunAsync"/> parses it. Nothing runs: no server, no file, no credential store.
/// </remarks>
public sealed partial class CliDocsCommandTests
{
    /// <summary>The documents whose commands are checked, relative to the repository root.</summary>
    private static readonly string[] Documents =
    [
        "docs/cli.md", "docs/sdk-consent.md", "README.md", "CONTRIBUTING.md", "SECURITY.md",
        "sdk/web/README.md", "sdk/android/README.md", "sdk/ios/README.md",
    ];

    /// <summary>The CLI guide.</summary>
    private const string Guide = "docs/cli.md";

    /// <summary>The headings of the guide that the README, the release notes and the guide itself link to.</summary>
    private static readonly string[] RequiredAnchors =
    [
        "install", "verify-the-download", "sign-in", "single-sign-on", "first-steps", "instance-operator",
        "exit-codes", "shell-completion", "troubleshooting", "output-formats-and-scripting",
        "move-from-firebase-dynamic-links",
    ];

    /// <summary>Values of placeholders that <c>x</c> would not satisfy; a choice such as <c>&lt;a|b&gt;</c> takes its first value.</summary>
    private static readonly Dictionary<string, string> PlaceholderValues = new(StringComparer.Ordinal)
    {
        ["n"] = "1",
        ["port"] = "8765",
        ["pixels"] = "512",
        ["duration"] = "10m",
        ["time"] = "2026-12-31T23:59",
        ["shell"] = "bash",
    };

    /// <summary>The prefixes a command may carry in the docs: a prompt, <c>sudo</c> or an opening parenthesis.</summary>
    private static readonly string[] CommandPrefixes = ["$ ", "PS> ", "sudo ", "("];

    /// <summary>The info strings of fenced blocks that readers paste into bash or zsh.</summary>
    private static readonly string[] ShellLanguages = ["sh", "bash", "zsh", "shell", "console"];

    /// <summary>The documents whose command block runs every test suite of the repository.</summary>
    private static readonly string[] SuiteDocuments = ["CONTRIBUTING.md", "README.md"];

    /// <summary>The program word every command starts with.</summary>
    private const string Program = "kyberware ";

    [Fact]
    public void Every_kyberware_command_in_the_docs_parses()
    {
        List<string> failures = [];
        int checkedCommands = 0;

        foreach (string document in Documents)
        {
            foreach (DocCommand command in ReadCommands(document))
            {
                checkedCommands++;
                string? problem = ParseProblem(command.Arguments);
                if (problem is not null)
                {
                    failures.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{command.File}:{command.Line}: `{command.Text}`: {problem}"));
                }
            }
        }

        Assert.True(checkedCommands > 0, "No kyberware command was found in the docs.");
        Assert.True(
            failures.Count == 0,
            "These documented commands do not parse with the built CLI:\n" + string.Join('\n', failures));
    }

    [Fact]
    public void The_cli_guide_documents_at_least_60_commands()
    {
        int count = ReadCommands(Guide).Count;

        Assert.True(count >= 60, string.Create(CultureInfo.InvariantCulture, $"{Guide} holds only {count} kyberware commands."));
    }

    [Fact]
    public void The_cli_guide_has_every_heading_that_other_documents_link_to()
    {
        HashSet<string> anchors = HeadingAnchors(ReadDocument(Guide));

        string[] missing = [.. RequiredAnchors.Where(anchor => !anchors.Contains(anchor))];

        Assert.True(missing.Length == 0, $"{Guide} has no heading for: #" + string.Join(", #", missing));
    }

    [Fact]
    public void Every_link_into_the_cli_guide_names_one_of_its_headings()
    {
        HashSet<string> anchors = HeadingAnchors(ReadDocument(Guide));
        List<string> failures = [];

        foreach (string document in Documents)
        {
            string[] lines = ReadDocument(document);
            for (int i = 0; i < lines.Length; i++)
            {
                MatchCollection links = string.Equals(document, Guide, StringComparison.Ordinal)
                    ? OwnAnchorLink().Matches(lines[i])
                    : GuideAnchorLink().Matches(lines[i]);
                foreach (Match link in links)
                {
                    string anchor = link.Groups["anchor"].Value;
                    if (!anchors.Contains(anchor))
                    {
                        failures.Add(string.Create(CultureInfo.InvariantCulture, $"{document}:{i + 1}: #{anchor}"));
                    }
                }
            }
        }

        Assert.True(
            failures.Count == 0,
            $"These links name no heading of {Guide}:\n" + string.Join('\n', failures));
    }

    /// <summary>
    /// zsh, the default shell on macOS, reads <c>#</c> as a comment in an interactive shell only with the option
    /// <c>interactivecomments</c>, which is off by default: a pasted <c>os=linux # linux or macos</c> runs a command
    /// named <c>#</c> and leaves <c>os</c> unset, and <c>… | shasum -a 256 -c # macOS</c> checks files named
    /// <c>#</c> and <c>macOS</c>. Shell blocks therefore carry no comments; the prose around them explains.
    /// </summary>
    [Fact]
    public void Shell_blocks_carry_no_comments_that_zsh_would_run()
    {
        List<string> failures = [];

        foreach (string document in Documents)
        {
            string[] lines = ReadDocument(document);
            string? fence = null;
            bool shell = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (fence is null)
                {
                    Match open = FenceLine().Match(trimmed);
                    if (open.Success)
                    {
                        fence = open.Groups["fence"].Value;
                        shell = ShellLanguages.Contains(trimmed[fence.Length..].Trim(), StringComparer.Ordinal);
                    }
                }
                else if (trimmed.StartsWith(fence, StringComparison.Ordinal) && trimmed.TrimStart(fence[0]).Length == 0)
                {
                    fence = null;
                }
                else if (shell && HasShellComment(trimmed))
                {
                    failures.Add(string.Create(CultureInfo.InvariantCulture, $"{document}:{i + 1}: {trimmed}"));
                }
            }
        }

        Assert.True(
            failures.Count == 0,
            "These shell lines hold a # comment, which zsh runs as a command when pasted:\n" + string.Join('\n', failures));
    }

    [Theory]
    [InlineData("os=linux     # linux or macos", true)]
    [InlineData("# Verify the archive now", true)]
    [InlineData("grep x list.txt | shasum -a 256 -c   # macOS", true)]
    [InlineData("ls;# x", true)]
    [InlineData("grep \"  $archive\\$\" sums.txt | sha256sum -c", false)]
    [InlineData("echo 'a # b' \"c # d\"", false)]
    [InlineData("echo ${name#prefix} $# a\\#b", false)]
    [InlineData("curl -fsSLO https://example.com/docs/cli.md#install", false)]
    public void A_shell_comment_is_a_hash_that_starts_a_word_outside_quotes(string line, bool expected) =>
        Assert.Equal(expected, HasShellComment(line));

    [Fact]
    public void Contributing_and_the_readme_run_every_test_suite()
    {
        string[] suites =
        [
            .. new DirectoryInfo(Path.Combine(RepositoryRoot.Value, "tests")).GetDirectories()
                .Select(directory => directory.Name)
                .Where(name => name.EndsWith("Tests", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal),
        ];
        List<string> failures = [];

        foreach (string document in SuiteDocuments)
        {
            HashSet<string> lines = new(ReadDocument(document).Select(line => line.Trim()), StringComparer.Ordinal);
            failures.AddRange(suites
                .Where(suite => !lines.Contains($"dotnet run --project tests/{suite} -c Release"))
                .Select(suite => $"{document}: dotnet run --project tests/{suite} -c Release"));
        }

        Assert.Contains("Kyberware.Cli.Tests", suites);
        Assert.True(failures.Count == 0, "These test suites have no run command:\n" + string.Join('\n', failures));
    }

    [Theory]
    [InlineData("kyberware links get <link>", new[] { "links", "get", "x" })]
    [InlineData("kyberware keys create --name <your name> --role <owner|admin|editor|viewer>", new[] { "keys", "create", "--name", "x", "--role", "owner" })]
    [InlineData("kyberware links qr <link> -o <path|-> --size <pixels>", new[] { "links", "qr", "x", "-o", "path", "--size", "512" })]
    [InlineData("kyberware login --with-token < key.txt", new[] { "login", "--with-token" })]
    [InlineData("kyberware completion fish > ~/.config/fish/completions/kyberware.fish", new[] { "completion", "fish" })]
    [InlineData("kyberware completion powershell | Out-String | Invoke-Expression", new[] { "completion", "powershell" })]
    [InlineData("kyberware links list --json 2> errors.txt", new[] { "links", "list", "--json" })]
    [InlineData("kyberware status && echo done", new[] { "status" })]
    [InlineData("kyberware status; kyberware whoami", new[] { "status" })]
    [InlineData("kyberware status   # read only", new[] { "status" })]
    [InlineData("kyberware links create --title \"Winter; sale #1 | a>b\" --note 'it''s'", new[] { "links", "create", "--title", "Winter; sale #1 | a>b", "--note", "its" })]
    public void A_documented_command_becomes_the_arguments_the_shell_would_pass(string command, string[] expected)
    {
        Assert.Equal(expected, ToArguments(command));
    }

    [Theory]
    [InlineData("$ kyberware status", "kyberware status")]
    [InlineData("PS> kyberware status", "kyberware status")]
    [InlineData("sudo kyberware status", "kyberware status")]
    [InlineData("(kyberware links list --json | ConvertFrom-Json) | Select-Object slug", "kyberware links list --json | ConvertFrom-Json) | Select-Object slug")]
    [InlineData("kyberware", null)]
    [InlineData("kyberware.exe --version", null)]
    [InlineData("eval \"$(kyberware completion bash)\"", null)]
    public void Only_a_candidate_that_starts_with_the_program_word_is_a_command(string candidate, string? expected)
    {
        Assert.Equal(expected, AsCommand(candidate));
    }

    [Fact]
    public void Fenced_continuations_join_and_inline_spans_in_table_rows_are_unescaped()
    {
        string[] lines =
        [
            "Text with `kyberware links list --tag q4` and ``kyberware status``.",
            "| `kyberware completion fish \\| source` | cell |",
            "```sh",
            "kyberware links create https://shop.example.com/autumn \\",
            "  --slug autumn",
            "```",
            "```powershell",
            "kyberware links list `",
            "  --json",
            "```",
        ];

        string[] candidates = [.. Candidates("test.md", lines).Select(candidate => candidate.Text)];

        Assert.Contains("kyberware links list --tag q4", candidates);
        Assert.Contains("kyberware status", candidates);
        Assert.Contains("kyberware completion fish | source", candidates);
        Assert.Contains("kyberware links create https://shop.example.com/autumn --slug autumn", candidates);
        Assert.Contains("kyberware links list --json", candidates);
    }

    [Theory]
    [InlineData("# Kyberware CLI", "kyberware-cli")]
    [InlineData("## Verify the download", "verify-the-download")]
    [InlineData("### `links test`, `qr`, `import`", "links-test-qr-import")]
    [InlineData("### `apps` and `apps sdk-keys`", "apps-and-apps-sdk-keys")]
    public void Heading_anchors_follow_github(string heading, string anchor)
    {
        Assert.Contains(anchor, HeadingAnchors([heading]));
    }

    /// <summary>The documented commands of one document, in order.</summary>
    /// <param name="document">The document, relative to the repository root.</param>
    /// <returns>Each command with its file, line, text and arguments.</returns>
    private static List<DocCommand> ReadCommands(string document)
    {
        List<DocCommand> commands = [];
        foreach (Candidate candidate in Candidates(document, ReadDocument(document)))
        {
            string? command = AsCommand(candidate.Text);
            if (command is not null)
            {
                commands.Add(new DocCommand(document, candidate.Line, command, ToArguments(command)));
            }
        }

        return commands;
    }

    /// <summary>
    /// Why a command line does not parse, or <see langword="null"/> when it does. A bare group such as
    /// <c>kyberware stats</c> passes when its only error is the missing subcommand.
    /// </summary>
    /// <param name="arguments">The arguments after the program word.</param>
    /// <returns>The parse errors joined, or <see langword="null"/>.</returns>
    private static string? ParseProblem(IReadOnlyList<string> arguments)
    {
        RootCommand root = CliApplication.CreateRootCommand(CreateServices());
        ParseResult parse = root.Parse(arguments, new ParserConfiguration { ResponseFileTokenReplacer = null });
        if (parse.Errors.Count == 0)
        {
            return null;
        }

        Command command = parse.CommandResult.Command;
        bool bareGroup = parse.Errors.Count == 1
            && command.Subcommands.Count > 0
            && command.Action is null
            && parse.Errors[0].SymbolResult is CommandResult result
            && ReferenceEquals(result.Command, command);
        return bareGroup ? null : string.Join(" ", parse.Errors.Select(error => error.Message));
    }

    /// <summary>
    /// Services for building the command tree only: no command runs, so no request, prompt or credential store is
    /// ever used.
    /// </summary>
    /// <returns>The services.</returns>
    private static CliServices CreateServices() =>
        new()
        {
            Environment = new CliEnvironment(
                new Dictionary<string, string?>(StringComparer.Ordinal),
                OSPlatform.Create("TEST"),
                isInputRedirected: true,
                isOutputRedirected: true,
                isErrorRedirected: true,
                homeDirectory: Path.GetTempPath()),
            Stdout = TextWriter.Null,
            Stderr = TextWriter.Null,
            Stdin = TextReader.Null,
            HttpClients = () => throw new InvalidOperationException("Parsing a documented command sends no request."),
            CredentialStores = _ => new InMemoryCredentialStore(),
        };

    /// <summary>
    /// The candidates of a document: every line of a fenced block, continuations joined, and every inline code span
    /// outside fenced blocks.
    /// </summary>
    /// <param name="document">The document name, for messages.</param>
    /// <param name="lines">The lines of the document.</param>
    /// <returns>The candidates in document order.</returns>
    private static List<Candidate> Candidates(string document, string[] lines)
    {
        List<Candidate> candidates = [];
        StringBuilder prose = new();
        string? fence = null;
        StringBuilder? joined = null;
        int joinedLine = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();
            if (fence is null)
            {
                Match open = FenceLine().Match(trimmed);
                if (open.Success)
                {
                    fence = open.Groups["fence"].Value;
                    prose.Append('\n');
                    continue;
                }

                prose.Append(line).Append('\n');
                continue;
            }

            prose.Append('\n');
            if (trimmed.StartsWith(fence, StringComparison.Ordinal) && trimmed.TrimStart(fence[0]).Length == 0)
            {
                fence = null;
                continue;
            }

            bool continues = trimmed.EndsWith('\\') || (trimmed.EndsWith('`') && trimmed.Length > 1 && trimmed[^2] == ' ');
            string part = continues ? trimmed[..^1].TrimEnd() : trimmed;
            if (joined is null)
            {
                joined = new StringBuilder(part);
                joinedLine = i + 1;
            }
            else
            {
                joined.Append(' ').Append(part);
            }

            if (!continues)
            {
                candidates.Add(new Candidate(joinedLine, joined.ToString()));
                joined = null;
            }
        }

        if (joined is not null)
        {
            candidates.Add(new Candidate(joinedLine, joined.ToString()));
        }

        candidates.AddRange(InlineSpans(lines, prose.ToString()));
        Assert.True(fence is null, $"{document} has a fenced block that is not closed.");
        return [.. candidates.OrderBy(candidate => candidate.Line)];
    }

    /// <summary>
    /// The inline code spans of the prose (CommonMark: a run of backticks up to the next run of the same length within
    /// one paragraph). In a table row, <c>\|</c> is unescaped.
    /// </summary>
    /// <param name="lines">The lines of the document, to tell table rows.</param>
    /// <param name="prose">The document with the lines of fenced blocks left empty.</param>
    /// <returns>The spans.</returns>
    private static IEnumerable<Candidate> InlineSpans(string[] lines, string prose)
    {
        int i = 0;
        while (i < prose.Length)
        {
            char c = prose[i];
            if (c == '\\' && i + 1 < prose.Length && prose[i + 1] == '`')
            {
                i += 2;
                continue;
            }

            if (c != '`')
            {
                i++;
                continue;
            }

            int start = i;
            while (i < prose.Length && prose[i] == '`')
            {
                i++;
            }

            int length = i - start;
            int close = FindClosingRun(prose, i, length);
            if (close < 0)
            {
                continue;
            }

            string content = prose[i..close].Replace('\n', ' ');
            if (content.Length > 2 && content[0] == ' ' && content[^1] == ' ' && content.Trim().Length > 0)
            {
                content = content[1..^1];
            }

            int line = 1 + prose.AsSpan(0, start).Count('\n');
            if (lines[line - 1].TrimStart().StartsWith('|'))
            {
                content = content.Replace("\\|", "|", StringComparison.Ordinal);
            }

            yield return new Candidate(line, content.Trim());
            i = close + length;
        }
    }

    /// <summary>Finds the next run of exactly <paramref name="length"/> backticks before the paragraph ends.</summary>
    /// <param name="text">The text.</param>
    /// <param name="from">Where to start looking.</param>
    /// <param name="length">The length of the opening run.</param>
    /// <returns>The index of the closing run, or -1.</returns>
    private static int FindClosingRun(string text, int from, int length)
    {
        int i = from;
        while (i < text.Length)
        {
            if (text[i] == '\n' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                return -1;
            }

            if (text[i] != '`')
            {
                i++;
                continue;
            }

            int start = i;
            while (i < text.Length && text[i] == '`')
            {
                i++;
            }

            if (i - start == length)
            {
                return start;
            }
        }

        return -1;
    }

    /// <summary>The command a candidate holds, without its prompt or prefix, or <see langword="null"/>.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <returns>The command, starting with <c>kyberware </c>, or <see langword="null"/>.</returns>
    private static string? AsCommand(string candidate)
    {
        string text = candidate.Trim();
        foreach (string prefix in CommandPrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                text = text[prefix.Length..].TrimStart();
                break;
            }
        }

        return text.StartsWith(Program, StringComparison.Ordinal) ? text : null;
    }

    /// <summary>
    /// The arguments a shell passes for a documented command: placeholders replaced, cut at the first shell operator,
    /// split with shell quoting, without the program word.
    /// </summary>
    /// <param name="command">The command, starting with <c>kyberware </c>.</param>
    /// <returns>The arguments.</returns>
    private static string[] ToArguments(string command)
    {
        string filled = Placeholder().Replace(command, match => PlaceholderValue(match.Groups["name"].Value));
        List<string> words = SplitWords(filled);
        return [.. words.Skip(1)];
    }

    /// <summary>The value of a placeholder: the first of several choices, a value from the map, else <c>x</c>.</summary>
    /// <param name="name">The text between the angle brackets.</param>
    /// <returns>The value.</returns>
    private static string PlaceholderValue(string name)
    {
        int bar = name.IndexOf('|', StringComparison.Ordinal);
        if (bar >= 0)
        {
            return name[..bar];
        }

        return PlaceholderValues.TryGetValue(name, out string? value) ? value : "x";
    }

    /// <summary>
    /// Splits a command line into words with shell quoting (<c>'…'</c> literal, <c>"…"</c> with <c>\"</c> and
    /// <c>\\</c>) and stops at the first unquoted <c>|</c>, <c>&amp;&amp;</c>, <c>;</c>, <c>#</c> or <c>)</c>, or a
    /// <c>&lt;</c>, <c>&gt;</c> or <c>2&gt;</c> that starts a word.
    /// </summary>
    /// <param name="line">The command line.</param>
    /// <returns>The words.</returns>
    private static List<string> SplitWords(string line)
    {
        List<string> words = [];
        StringBuilder word = new();
        bool inWord = false;
        int i = 0;
        while (i < line.Length)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                if (inWord)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    inWord = false;
                }

                i++;
                continue;
            }

            if (!inWord && (c is '<' or '>' || line.AsSpan(i).StartsWith("2>", StringComparison.Ordinal)))
            {
                break;
            }

            if (c is '|' or ';' or '#' or ')' || line.AsSpan(i).StartsWith("&&", StringComparison.Ordinal))
            {
                break;
            }

            inWord = true;
            if (c == '\'')
            {
                int end = line.IndexOf('\'', i + 1);
                end = end < 0 ? line.Length : end;
                word.Append(line, i + 1, end - i - 1);
                i = end + 1;
                continue;
            }

            if (c == '"')
            {
                i++;
                while (i < line.Length && line[i] != '"')
                {
                    if (line[i] == '\\' && i + 1 < line.Length && line[i + 1] is '"' or '\\')
                    {
                        i++;
                    }

                    word.Append(line[i]);
                    i++;
                }

                i++;
                continue;
            }

            word.Append(c);
            i++;
        }

        if (inWord)
        {
            words.Add(word.ToString());
        }

        return words;
    }

    /// <summary>
    /// Whether a shell line holds a comment: a <c>#</c> outside quotes and not escaped that starts a word (at the start
    /// of the line, after white space or after <c>;</c>, <c>|</c>, <c>&amp;</c>, <c>(</c> or <c>)</c>).
    /// </summary>
    /// <param name="line">The line.</param>
    /// <returns><see langword="true"/> when bash reads part of the line as a comment.</returns>
    private static bool HasShellComment(string line)
    {
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else if (quote == '"' && c == '\\')
                {
                    i++;
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == '\\')
            {
                i++;
            }
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]) || line[i - 1] is ';' or '|' or '&' or '(' or ')'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The GitHub anchors of the headings of a document, outside fenced blocks.</summary>
    /// <param name="lines">The lines of the document.</param>
    /// <returns>The anchors, a repeated one with <c>-1</c>, <c>-2</c>… as GitHub numbers them.</returns>
    private static HashSet<string> HeadingAnchors(string[] lines)
    {
        HashSet<string> anchors = new(StringComparer.Ordinal);
        Dictionary<string, int> seen = new(StringComparer.Ordinal);
        bool inFence = false;
        foreach (string line in lines)
        {
            if (FenceLine().IsMatch(line.Trim()))
            {
                inFence = !inFence;
                continue;
            }

            Match heading = Heading().Match(line);
            if (inFence || !heading.Success)
            {
                continue;
            }

            string slug = Slug(heading.Groups["text"].Value);
            int count = seen.TryGetValue(slug, out int previous) ? previous + 1 : 0;
            seen[slug] = count;
            anchors.Add(count == 0 ? slug : string.Create(CultureInfo.InvariantCulture, $"{slug}-{count}"));
        }

        return anchors;
    }

    /// <summary>GitHub's heading slug: lower case, punctuation other than <c>-</c> and <c>_</c> removed, spaces to <c>-</c>.</summary>
    /// <param name="text">The heading text.</param>
    /// <returns>The slug.</returns>
    private static string Slug(string text)
    {
        StringBuilder slug = new();
        foreach (char c in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                slug.Append(c);
            }
            else if (c == ' ')
            {
                slug.Append('-');
            }
        }

        return slug.ToString();
    }

    /// <summary>Reads a document of the repository, line by line.</summary>
    /// <param name="document">The document, relative to the repository root.</param>
    /// <returns>Its lines.</returns>
    private static string[] ReadDocument(string document) =>
        File.ReadAllText(Path.Combine(RepositoryRoot.Value, document))
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');

    /// <summary>The checked-out repository: the first directory above the test binary that holds <c>Kyberware.sln</c>.</summary>
    private static readonly Lazy<string> RepositoryRoot = new(() =>
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Kyberware.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException(
            "The repository root was not found above " + AppContext.BaseDirectory + ". The docs are read from the source tree.");
    });

    /// <summary>The opening or closing line of a fenced block: three or more backticks or tildes.</summary>
    [GeneratedRegex("^(?<fence>`{3,}|~{3,})", RegexOptions.CultureInvariant)]
    private static partial Regex FenceLine();

    /// <summary>A Markdown heading.</summary>
    [GeneratedRegex("^#{1,6}[ \t]+(?<text>.+?)[ \t]*#*[ \t]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Heading();

    /// <summary>A placeholder: <c>&lt;</c>, a letter, anything but angle brackets, <c>&gt;</c>.</summary>
    [GeneratedRegex("<(?<name>[A-Za-z][^<>]*)>", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    /// <summary>A link into the CLI guide with an anchor, from another document.</summary>
    [GeneratedRegex(@"docs/cli\.md#(?<anchor>[A-Za-z0-9_-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex GuideAnchorLink();

    /// <summary>A link to an anchor of the same document.</summary>
    [GeneratedRegex(@"\]\(#(?<anchor>[A-Za-z0-9_-]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex OwnAnchorLink();

    /// <summary>A candidate: a line of a fenced block or an inline code span.</summary>
    /// <param name="Line">The line it starts on, counted from 1.</param>
    /// <param name="Text">Its text.</param>
    private sealed record Candidate(int Line, string Text);

    /// <summary>A documented command.</summary>
    /// <param name="File">The document.</param>
    /// <param name="Line">The line it starts on.</param>
    /// <param name="Text">The command as written.</param>
    /// <param name="Arguments">The arguments a shell would pass.</param>
    private sealed record DocCommand(string File, int Line, string Text, string[] Arguments);
}
