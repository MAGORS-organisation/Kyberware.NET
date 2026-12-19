using System.Globalization;

using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Output;

public sealed class OutputWriterSectionTests
{
    [Fact]
    public void A_section_is_a_blank_line_a_heading_and_a_label_value_block()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteDetails(OutputSamples.Tenant(), [("Link", "go.example.com/autumn")]);
        capture.Writer.WriteSection("Client", [("Web URL", "https://shop.example.com/autumn"), ("Store URL", null)]);

        string[] expected =
        [
            "Link  go.example.com/autumn",
            string.Empty,
            "Client",
            "Web URL    https://shop.example.com/autumn",
            "Store URL  -",
        ];
        Assert.Equal(expected, capture.StdoutLines);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void A_section_without_a_heading_is_a_blank_line_and_the_block()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteSection(null, [("Version", "3")]);

        string[] expected = [string.Empty, "Version  3"];
        Assert.Equal(expected, capture.StdoutLines);
    }

    [Fact]
    public void Section_lines_are_indented_under_the_heading_and_sanitized()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteSectionLines("Routing", ["1. platform ios → app or store", "2. everyone else → web\u001b[31m"]);

        string[] expected =
        [
            string.Empty,
            "Routing",
            "  1. platform ios → app or store",
            "  2. everyone else → web�[31m",
        ];
        Assert.Equal(expected, capture.StdoutLines);
    }

    [Fact]
    public void A_section_list_is_a_heading_and_a_table()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteSectionList("Trace", OutputSamples.Links(), OutputSamples.LinkColumns);

        string[] expected =
        [
            string.Empty,
            "Trace",
            "Name   Clicks  Target",
            "alpha      12  https://a.example/?a=1&b=2",
            "b       12345  -",
        ];
        Assert.Equal(expected, capture.StdoutLines);
    }

    [Fact]
    public void The_heading_is_bold_when_colors_are_on()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);

        capture.Writer.WriteSectionLines("Routing", ["1. everyone → web"]);

        Assert.Contains(OutputSamples.Esc + "[1mRouting", capture.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Json")]
    [InlineData("Yaml")]
    [InlineData("Csv")]
    public void Sections_write_nothing_in_the_machine_formats(string format)
    {
        using OutputCapture capture = new(Enum.Parse<OutputFormat>(format));

        capture.Writer.WriteSection("Client", [("Web URL", "https://shop.example.com/autumn")]);
        capture.Writer.WriteSection(null, [("Version", "3")]);
        capture.Writer.WriteSectionLines("Routing", ["1. everyone → web"]);
        capture.Writer.WriteSectionList("Trace", OutputSamples.Links(), OutputSamples.LinkColumns);

        Assert.Equal(string.Empty, capture.Stdout);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void A_section_list_without_columns_is_refused()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        Assert.Throws<ArgumentException>(() => capture.Writer.WriteSectionList("Trace", OutputSamples.Links(), Array.Empty<Column<SampleLink>>()));
    }

    [Fact]
    public void A_heading_is_the_text_then_two_spaces_and_the_note()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteHeading("Kyberware setup", "· kyberware.example.com · workspace Default");
        capture.Writer.WriteHeading("Health", null);

        string[] expected = ["Kyberware setup  · kyberware.example.com · workspace Default", "Health"];
        Assert.Equal(expected, capture.StdoutLines);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void Two_checklists_with_one_layout_print_the_status_example()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        ChecklistItem[] setup = ChecklistSamples.Setup();
        ChecklistItem[] health = ChecklistSamples.Health();
        ChecklistLayout layout = ChecklistLayout.For(setup, health);

        capture.Writer.WriteHeading("Kyberware CLI 1.0.0-a1", "· kyberware.example.com · workspace Default");
        capture.Writer.WriteChecklist("Setup", "2 of 5 done", setup, layout);
        capture.Writer.WriteChecklist("Health", null, health, layout);

        Assert.Equal(ChecklistSamples.ExpectedLines(), capture.StdoutLines);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void A_checklist_of_its_own_aligns_on_its_own_labels()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        ChecklistItem[] items =
        [
            new(ChecklistMark.Failed, "DNS", "failed", [("next", "kyberware domains verify go.example.com")]),
            new(ChecklistMark.Done, "HTTPS", "ok", []),
        ];

        capture.Writer.WriteChecklist("Checks of go.example.com", "2026-12-01 12:00", items, ChecklistLayout.For(items));

        string[] expected =
        [
            string.Empty,
            "Checks of go.example.com  2026-12-01 12:00",
            "  ✗ DNS     failed",
            new string(' ', 12) + "next  kyberware domains verify go.example.com",
            "  ✓ HTTPS   ok",
        ];
        Assert.Equal(expected, capture.StdoutLines);
    }

    [Fact]
    public void Checklist_text_from_the_server_is_sanitized_and_never_markup()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);
        ChecklistItem[] items =
        [
            new(ChecklistMark.Attention, "App", "iOS · [red]shop[/] :fire:\u001b]0;pwned\u0007", [("next", "kyberware apps get x\u001b[2J")]),
        ];

        capture.Writer.WriteChecklist("Setup", null, items, ChecklistLayout.For(items));

        string written = capture.Stdout;
        Assert.Contains("iOS · [red]shop[/] :fire:�]0;pwned�", written, StringComparison.Ordinal);
        Assert.Contains("kyberware apps get x�[2J", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0007", written, StringComparison.Ordinal);
        Assert.DoesNotContain(OutputSamples.Esc + "]", written, StringComparison.Ordinal);
        Assert.DoesNotContain(OutputSamples.Esc + "[2J", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\U0001F525", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Checklist_marks_heading_note_and_detail_labels_are_styled_when_colors_are_on()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);
        ChecklistItem[] items =
        [
            new(ChecklistMark.Done, "Domain", "go.example.com", []),
            new(ChecklistMark.Attention, "DNS check", "waiting", [("then", "kyberware domains verify go.example.com")]),
            new(ChecklistMark.Failed, "API keys", "expiring", []),
            new(ChecklistMark.Open, "First link", "none yet", []),
        ];

        capture.Writer.WriteChecklist("Setup", "1 of 5 done", items, ChecklistLayout.For(items));

        string written = capture.Stdout;
        Assert.Contains(OutputSamples.Esc + "[1mSetup", written, StringComparison.Ordinal);
        Assert.Contains(OutputSamples.Esc + "[2m1 of 5 done", written, StringComparison.Ordinal);
        Assert.Contains(OutputSamples.Esc + "[32m✓", written, StringComparison.Ordinal);
        Assert.Contains(OutputSamples.Esc + "[93m!", written, StringComparison.Ordinal);
        Assert.Contains(OutputSamples.Esc + "[91m✗", written, StringComparison.Ordinal);
        Assert.Contains(OutputSamples.Esc + "[2m·", written, StringComparison.Ordinal);
        Assert.Contains(OutputSamples.Esc + "[2mthen", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Copyable_rows_follow_a_heading_and_align_their_values()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteCopyable(
            "DNS record",
            [("Name", "_kyberware-verify.go.example.com"), ("Type", "TXT"), ("Value", ChecklistSamples.TxtValue)]);

        string[] expected =
        [
            string.Empty,
            "DNS record",
            "  Name   _kyberware-verify.go.example.com",
            "  Type   TXT",
            "  Value  " + ChecklistSamples.TxtValue,
        ];
        Assert.Equal(expected, capture.StdoutLines);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void Copyable_rows_without_a_heading_are_the_rows_alone()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        capture.Writer.WriteCopyable(null, [("Key", "kybsdk_SdKy1234_secret")]);

        string[] expected = ["  Key  kybsdk_SdKy1234_secret"];
        Assert.Equal(expected, capture.StdoutLines);
    }

    [Fact]
    public void Copyable_values_are_sanitized_and_never_markup()
    {
        using OutputCapture capture = new(OutputFormat.Table, colors: true);

        capture.Writer.WriteCopyable(null, [("Value", "kyberware-verify=[bold]x:fire:\u001b[2J\ny")]);

        string written = capture.Stdout;
        Assert.Contains("kyberware-verify=[bold]x:fire:�[2J�y", written, StringComparison.Ordinal);
        Assert.DoesNotContain(OutputSamples.Esc + "[2J", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Checklist_and_copyable_lines_are_never_broken_on_a_narrow_console()
    {
        using StringWriter stdout = new(CultureInfo.InvariantCulture);
        using StringWriter stderr = new(CultureInfo.InvariantCulture);
        IAnsiConsole console = ConsoleFactory.Create(stdout, colors: false);
        console.Profile.Width = 80;
        OutputWriter writer = new(console, ConsoleFactory.Create(stderr, colors: false), OutputFormat.Table);
        string value = "kyberware-verify=" + new string('x', 103);
        ChecklistItem[] items = [new(ChecklistMark.Attention, "DNS check", "waiting " + new string('y', 100), [("value", value)])];

        writer.WriteHeading("Kyberware setup", "· " + new string('z', 100));
        writer.WriteChecklist("Setup", null, items, ChecklistLayout.For(items));
        writer.WriteCopyable("DNS record", [("Value", value)]);

        Assert.Equal(120, value.Length);
        string[] expected =
        [
            "Kyberware setup  · " + new string('z', 100),
            string.Empty,
            "Setup",
            "  ! DNS check   waiting " + new string('y', 100),
            new string(' ', 16) + "value  " + value,
            string.Empty,
            "DNS record",
            "  Value  " + value,
        ];
        Assert.Equal(expected, OutputCapture.Lines(stdout.ToString()));
        Assert.Equal(80, console.Profile.Width);
    }

    [Fact]
    public void A_long_status_line_still_wraps_at_the_console_width()
    {
        using StringWriter stdout = new(CultureInfo.InvariantCulture);
        using StringWriter stderr = new(CultureInfo.InvariantCulture);
        IAnsiConsole console = ConsoleFactory.Create(stdout, colors: false);
        console.Profile.Width = 80;
        OutputWriter writer = new(console, ConsoleFactory.Create(stderr, colors: false), OutputFormat.Table);

        writer.Info(new string('w', 120));

        Assert.True(OutputCapture.Lines(stdout.ToString()).Length > 1, "The control case did not wrap, so the unbroken test proves nothing.");
    }
}
