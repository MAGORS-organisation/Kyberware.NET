using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Output;

public sealed class OutputWriterTableTests
{
    [Fact]
    public void List_is_a_borderless_table_with_right_aligned_numbers()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteList(OutputSamples.Links(), OutputSamples.LinkColumns);

        // Exactly as written: a row shorter than the last column ends at its value, with no padding.
        string[] expected =
        [
            "Name   Clicks  Target",
            "alpha      12  https://a.example/?a=1&b=2",
            "b       12345  -",
        ];
        Assert.Equal(expected, OutputCapture.RawLines(capture.Stdout));
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void Table_header_is_bold_when_colors_are_on()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);

        capture.Writer.WriteList(OutputSamples.Links(), OutputSamples.LinkColumns);

        Assert.Contains(OutputSamples.Esc + "[1mName", capture.Stdout, StringComparison.Ordinal);
        Assert.Contains("alpha", capture.Stdout, StringComparison.Ordinal);

        // The styled header and the dim dash keep their styles and are not followed by padding.
        string[] written = OutputCapture.RawLines(capture.Stdout);
        Assert.Equal(3, written.Length);
        Assert.EndsWith(OutputSamples.Esc + "[1mTarget" + OutputSamples.Esc + "[0m", written[0], StringComparison.Ordinal);
        Assert.EndsWith(OutputSamples.Esc + "[2m-" + OutputSamples.Esc + "[0m", written[2], StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_list_shows_the_empty_message_as_an_info_line()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteList(Array.Empty<SampleLink>(), OutputSamples.LinkColumns, "No links yet.");

        string[] expected = ["· No links yet."];
        Assert.Equal(expected, capture.StdoutLines);
    }

    [Fact]
    public void Empty_list_without_a_message_shows_the_generic_one()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteList(Array.Empty<SampleLink>(), OutputSamples.LinkColumns);

        string[] expected = ["· " + OutputWriter.DefaultEmptyMessage];
        Assert.Equal(expected, capture.StdoutLines);
    }

    [Fact]
    public void List_without_columns_is_refused()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        Assert.Throws<ArgumentException>(() => capture.Writer.WriteList(OutputSamples.Links(), Array.Empty<Column<SampleLink>>()));
    }

    [Fact]
    public void Cell_values_are_shown_literally_and_cannot_inject_escape_sequences()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        SampleLink hostile = new("[red]x[/]" + OutputSamples.Esc + "]0;title", 1, null, true);

        capture.Writer.WriteList([hostile], OutputSamples.LinkColumns);

        Assert.Contains("[red]x[/]" + TerminalText.Replacement + "]0;title", capture.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(OutputSamples.Esc, capture.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Emoji_codes_in_values_are_not_expanded()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);
        SampleLink link = new("done:check_mark:", 1, null, true);

        capture.Writer.WriteList([link], OutputSamples.LinkColumns);
        capture.Writer.Success("Created done:check_mark:");

        Assert.Contains("done:check_mark:", capture.StdoutLines[1], StringComparison.Ordinal);
        Assert.Contains("Created done:check_mark:", capture.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Details_align_the_values_and_show_a_dash_for_an_absent_value()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteDetails(
            OutputSamples.Tenant(),
            [("Server", "https://go.example.com"), ("Workspace", null)]);

        string[] expected =
        [
            "Server     https://go.example.com",
            "Workspace  -",
        ];
        Assert.Equal(expected, OutputCapture.RawLines(capture.Stdout));
    }

    [Fact]
    public void Object_in_table_format_lists_its_members_with_readable_labels()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteObject(OutputSamples.Tenant());

        string[] lines = capture.StdoutLines;
        Assert.Contains("Slug          acme", lines);
        Assert.Contains("Consent mode  opt_in", lines);
        Assert.Contains("Created at    2026-11-30T10:00:00+00:00", lines);
        Assert.Equal(6, lines.Length);
    }

    [Fact]
    public void Success_and_info_go_to_stdout_and_warnings_to_stderr()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.Success("Signed in to https://go.example.com · workspace Acme (acme)");
        capture.Writer.Info("Using profile default.");
        capture.Writer.Warning("The key expires tomorrow.");

        string[] expectedStdout =
        [
            "✓ Signed in to https://go.example.com · workspace Acme (acme)",
            "· Using profile default.",
        ];
        Assert.Equal(expectedStdout, capture.StdoutLines);
        string[] expectedStderr = ["! The key expires tomorrow."];
        Assert.Equal(expectedStderr, capture.StderrLines);
    }

    [Fact]
    public void Status_text_with_markup_characters_is_shown_literally()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);

        capture.Writer.Info("Use [bold] as a value.");

        Assert.Contains("Use [bold] as a value.", capture.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_symbols_are_colored_when_colors_are_on()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);

        capture.Writer.Success("Done.");

        Assert.Contains(OutputSamples.Esc, capture.Stdout, StringComparison.Ordinal);
        Assert.Contains("✓", capture.Stdout, StringComparison.Ordinal);
        Assert.Contains("Done.", capture.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Error_writes_the_message_and_the_hint_to_stderr()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        CliError error = new("The request failed validation.\nslug: The slug is taken.", "Choose another slug.", ExitCodes.InvalidData);

        capture.Writer.Error(error, verbose: false, traceId: "0HN8TRACE");

        string[] expected =
        [
            "✗ The request failed validation.",
            "  slug: The slug is taken.",
            "  Choose another slug.",
        ];
        Assert.Equal(expected, capture.StderrLines);
        Assert.Equal(string.Empty, capture.Stdout);
        Assert.DoesNotContain("0HN8TRACE", capture.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Verbose_error_adds_the_trace_id()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        CliError error = new("The server did not accept the credential.", null, ExitCodes.Unauthorized);

        capture.Writer.Error(error, verbose: true, traceId: "0HN8TRACE");

        string[] expected =
        [
            "✗ The server did not accept the credential.",
            "  Trace ID: 0HN8TRACE",
        ];
        Assert.Equal(expected, capture.StderrLines);
    }

    [Fact]
    public void Verbose_error_without_a_trace_id_adds_nothing()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.Error(new CliError("Cannot reach the server.", null, ExitCodes.ServerError), verbose: true, traceId: null);

        string[] expected = ["✗ Cannot reach the server."];
        Assert.Equal(expected, capture.StderrLines);
    }

    [Fact]
    public void Long_status_and_hint_lines_stay_whole_on_a_writer_that_is_not_a_terminal()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        string success = "Link https://links.autumn-campaign.shop.example.com/spring-sale created: iOS visitors go to the app or "
            + "the App Store, Android visitors to the app or Google Play, and everyone else to "
            + "https://shop.example.com/collections/spring-sale?utm_source=newsletter.";
        string info = "links.autumn-campaign.shop.example.com is not verified yet. Add the TXT record "
            + "_kyberware-verify.links.autumn-campaign.shop.example.com, wait until your DNS provider publishes it, then run "
            + "`kyberware domains verify links.autumn-campaign.shop.example.com`.";
        string warning = "root-bootstrap is an Owner key without expiry. Replace it: "
            + "`kyberware keys create --name <name> --role owner --expires-in 90d`, sign in with the new key, then "
            + "`kyberware keys revoke root-bootstrap`. Create the next owner key before that one expires.";
        string message = "Cannot reach https://kyberware.autumn-campaign.shop.example.com: the connection timed out after 100 seconds "
            + "while the command was waiting for the answer to POST /v1/domains/0193a7c2-0000-7000-8000-000000000001/verify, "
            + "so the check may still run on the server.";
        string hint = "Run the steps as commands instead: `kyberware domains add <host>`, `kyberware domains verify <host>`, "
            + "`kyberware apps add ios <bundle-id> --team-id <team-id>` or "
            + "`kyberware apps add android <package-name> --fingerprint <sha256>`, `kyberware links create <url>`. "
            + "`kyberware status` shows what is left.";

        capture.Writer.Success(success);
        capture.Writer.Info(info);
        capture.Writer.Warning(warning);
        capture.Writer.Error(new CliError(message, hint, ExitCodes.Usage), verbose: false, traceId: null);

        // Longer than the 240 columns a redirected stream used to have, where each of them broke at a space.
        string[] texts = [success, info, warning, message, hint];
        Assert.All(texts, text => Assert.InRange(text.Length, 241, 400));
        string[] expectedStdout = ["✓ " + success, "· " + info];
        Assert.Equal(expectedStdout, OutputCapture.RawLines(capture.Stdout));
        string[] expectedStderr = ["! " + warning, "✗ " + message, "  " + hint];
        Assert.Equal(expectedStderr, OutputCapture.RawLines(capture.Stderr));
    }

    [Fact]
    public void A_long_table_row_and_a_long_detail_value_stay_on_one_line_and_pad_no_other_line_on_a_writer_that_is_not_a_terminal()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        string target = "https://shop.example.com/collections/spring-sale-2027?utm_source=newsletter&utm_medium=email"
            + "&utm_campaign=spring-sale-2027&utm_content=hero-banner-with-the-autumn-colours&utm_term=garden-furniture"
            + "&ref=links.autumn-campaign.shop.example.com&lang=en-GB&session=";
        target += new string('7', 1000 - target.Length);
        SampleLink[] links = [new("alpha", 12, target, true), new("b", 12345, null, false)];

        capture.Writer.WriteList(links, OutputSamples.LinkColumns);
        capture.Writer.WriteDetails(OutputSamples.Tenant(), [("Target URL", target), ("Slug", "acme"), ("Workspace", null)]);

        // Far longer than the 240 columns a redirected stream used to have. Exactly as written: the long
        // value ends its line, and every shorter line ends at its own value instead of being padded to
        // the long one.
        Assert.Equal(1000, target.Length);
        string[] expected =
        [
            "Name   Clicks  Target",
            "alpha      12  " + target,
            "b       12345  -",
            "Target URL  " + target,
            "Slug        acme",
            "Workspace   -",
        ];
        Assert.Equal(expected, OutputCapture.RawLines(capture.Stdout));
    }

    [Fact]
    public void Table_and_detail_lines_end_at_their_last_character_on_a_narrow_console()
    {
        using StringWriter stdout = new(CultureInfo.InvariantCulture);
        using StringWriter stderr = new(CultureInfo.InvariantCulture);
        IAnsiConsole console = ConsoleFactory.Create(stdout, colors: false);
        console.Profile.Width = 80;
        OutputWriter writer = new(console, ConsoleFactory.Create(stderr, colors: false), OutputFormat.Table);
        string title = string.Join(' ', Enumerable.Repeat("Garden furniture for the spring sale.", 5));
        SampleLink[] links = [new("alpha", 12, title, true), new("b", 12345, null, false)];

        writer.WriteList(links, OutputSamples.LinkColumns);
        writer.WriteDetails(OutputSamples.Tenant(), [("Title", title), ("Workspace", null)]);

        // A terminal still wraps a long value inside its column, but no line keeps the padding of its
        // column or the space the value was broken at.
        string[] written = OutputCapture.RawLines(stdout.ToString());
        Assert.True(written.Length > 6, "The value did not wrap, so the narrow case proves nothing.");
        Assert.All(written, line => Assert.InRange(line.Length, 1, 80));
        Assert.All(written, line => Assert.False(line.EndsWith(' '), "A line ends in a space: " + line));
        Assert.Equal("Name   Clicks  Target", written[0]);
        Assert.Contains("b       12345  -", written);
        Assert.Equal("Workspace  -", written[^1]);
    }

    [Fact]
    public void The_heading_is_bold_and_its_note_dim_when_colors_are_on()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);

        capture.Writer.WriteHeading("Kyberware setup", "· kyberware.example.com");

        Assert.Contains(OutputSamples.Esc + "[1mKyberware setup", capture.Stdout, StringComparison.Ordinal);
        Assert.Contains(OutputSamples.Esc + "[2m· kyberware.example.com", capture.Stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void Copyable_labels_are_bold_and_values_plain_when_colors_are_on()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);

        capture.Writer.WriteCopyable(null, [("Key", "kybsdk_SdKy1234_secret")]);

        Assert.Contains(OutputSamples.Esc + "[1mKey", capture.Stdout, StringComparison.Ordinal);
        Assert.Contains("  kybsdk_SdKy1234_secret", capture.Stdout, StringComparison.Ordinal);
    }
}
