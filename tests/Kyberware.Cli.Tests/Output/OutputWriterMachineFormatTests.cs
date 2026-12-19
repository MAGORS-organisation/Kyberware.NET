using System.Text.Json.Nodes;
using Kyberware.Cli.Http;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class OutputWriterMachineFormatTests
{
    [Fact]
    public void Json_list_uses_snake_case_names_and_two_space_indentation()
    {
        using OutputCapture capture = new(OutputFormat.Json);

        capture.Writer.WriteList(OutputSamples.Links(), OutputSamples.LinkColumns);

        string expected = OutputSamples.Text(
            "[",
            "  {",
            "    \"name\": \"alpha\",",
            "    \"clicks\": 12,",
            "    \"target_url\": \"https://a.example/?a=1&b=2\",",
            "    \"is_active\": true",
            "  },",
            "  {",
            "    \"name\": \"b\",",
            "    \"clicks\": 12345,",
            "    \"is_active\": false",
            "  }",
            "]");
        Assert.Equal(expected, capture.Stdout);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void Json_empty_list_is_an_empty_array_without_a_message()
    {
        using OutputCapture capture = new(OutputFormat.Json);

        capture.Writer.WriteList(Array.Empty<SampleLink>(), OutputSamples.LinkColumns, "No links yet.");

        Assert.Equal("[]\n", capture.Stdout);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void Json_object_is_the_wire_format_of_the_contract()
    {
        using OutputCapture capture = new(OutputFormat.Json);

        capture.Writer.WriteObject(OutputSamples.Tenant());

        string expected = OutputSamples.Text(
            "{",
            "  \"id\": \"0193a7c2-0000-7000-8000-000000000001\",",
            "  \"slug\": \"acme\",",
            "  \"name\": \"Acme\",",
            "  \"status\": \"active\",",
            "  \"consent_mode\": \"opt_in\",",
            "  \"created_at\": \"2026-11-30T10:00:00+00:00\"",
            "}");
        Assert.Equal(expected, capture.Stdout);
    }

    [Fact]
    public void Json_details_serialize_the_data_not_the_labels()
    {
        using OutputCapture capture = new(OutputFormat.Json);

        capture.Writer.WriteDetails(OutputSamples.Tenant(), [("Workspace", "Acme (acme)")]);

        Assert.Contains("\"consent_mode\": \"opt_in\"", capture.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Workspace", capture.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Yaml_list_is_a_sequence_of_mappings()
    {
        using OutputCapture capture = new(OutputFormat.Yaml);

        capture.Writer.WriteList(OutputSamples.Links(), OutputSamples.LinkColumns);

        string expected = OutputSamples.Text(
            "- name: alpha",
            "  clicks: 12",
            "  target_url: https://a.example/?a=1&b=2",
            "  is_active: true",
            "- name: b",
            "  clicks: 12345",
            "  is_active: false");
        Assert.Equal(expected, capture.Stdout);
    }

    [Fact]
    public void Yaml_object_quotes_identifiers_and_timestamps()
    {
        using OutputCapture capture = new(OutputFormat.Yaml);

        capture.Writer.WriteObject(OutputSamples.Tenant());

        string expected = OutputSamples.Text(
            "id: \"0193a7c2-0000-7000-8000-000000000001\"",
            "slug: acme",
            "name: Acme",
            "status: active",
            "consent_mode: opt_in",
            "created_at: \"2026-11-30T10:00:00+00:00\"");
        Assert.Equal(expected, capture.Stdout);
    }

    [Fact]
    public void Yaml_empty_list_is_an_empty_flow_sequence()
    {
        using OutputCapture capture = new(OutputFormat.Yaml);

        capture.Writer.WriteList(Array.Empty<SampleLink>(), OutputSamples.LinkColumns);

        Assert.Equal("[]\n", capture.Stdout);
    }

    [Fact]
    public void Csv_list_has_a_header_row_and_crlf_line_ends()
    {
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteList(OutputSamples.Links(), OutputSamples.LinkColumns);

        Assert.Equal("Name,Clicks,Target\r\nalpha,12,https://a.example/?a=1&b=2\r\nb,12345,\r\n", capture.Stdout);
    }

    [Fact]
    public void Csv_empty_list_is_the_header_row_only()
    {
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteList(Array.Empty<SampleLink>(), OutputSamples.LinkColumns, "No links yet.");

        Assert.Equal("Name,Clicks,Target\r\n", capture.Stdout);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void Csv_details_use_the_labels_as_the_header_row()
    {
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteDetails(OutputSamples.Tenant(), [("Server", "https://go.example.com"), ("Workspace, slug", null)]);

        Assert.Equal("Server,\"Workspace, slug\"\r\nhttps://go.example.com,\r\n", capture.Stdout);
    }

    [Fact]
    public void Csv_object_uses_the_member_names_as_the_header_row()
    {
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteObject(OutputSamples.Tenant());

        string expected =
            "id,slug,name,status,consent_mode,created_at\r\n"
            + "0193a7c2-0000-7000-8000-000000000001,acme,Acme,active,opt_in,2026-11-30T10:00:00+00:00\r\n";
        Assert.Equal(expected, capture.Stdout);
    }

    [Fact]
    public void Csv_on_a_terminal_replaces_controls_in_every_field_and_keeps_tabs_line_feeds_and_the_record_ends()
    {
        string r = new(TerminalText.Replacement, 1);
        SampleLink[] links =
        [
            new("a" + OutputSamples.Esc + "[2J", 1, "https://a.example/\rx", true),
            new("b\tc\nd" + (char)0x9B, 2, null, false),
        ];

        string list = TerminalCsv(writer => writer.WriteList(links, OutputSamples.LinkColumns));
        string details = TerminalCsv(writer => writer.WriteDetails(links[0], [("Name" + OutputSamples.Esc, "x\ry")]));

        Assert.Equal(
            "Name,Clicks,Target\r\n"
                + "a" + r + "[2J,1,https://a.example/" + r + "x\r\n"
                + "\"b\tc\nd" + r + "\",2,\r\n",
            list);
        Assert.Equal("Name" + r + "\r\nx" + r + "y\r\n", details);
    }

    [Fact]
    public void Csv_on_a_terminal_replaces_controls_in_an_object_too()
    {
        string r = new(TerminalText.Replacement, 1);
        Kyberware.Domain.Contracts.TenantResponse tenant = OutputSamples.Tenant() with { Name = "Ac" + OutputSamples.Esc + "me\r" };

        string csv = TerminalCsv(writer => writer.WriteObject(tenant));

        Assert.Contains(",Ac" + r + "me" + r + ",", csv, StringComparison.Ordinal);
        Assert.EndsWith("\r\n", csv, StringComparison.Ordinal);
    }

    [Fact]
    public void Csv_to_a_pipe_or_a_file_keeps_every_field_as_it_is()
    {
        SampleLink[] links = [new("a" + OutputSamples.Esc + "[2J", 1, "https://a.example/\rx", true)];
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteList(links, OutputSamples.LinkColumns);

        Assert.Equal(
            "Name,Clicks,Target\r\na" + OutputSamples.Esc + "[2J,1,\"https://a.example/\rx\"\r\n",
            capture.Stdout);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_context_writes_terminal_safe_csv_only_while_standard_output_is_a_terminal(bool terminal)
    {
        using Kyberware.Cli.Tests.Commands.CliHarness cli = new() { Interactive = terminal };
        Kyberware.Cli.Infrastructure.CliContext context = cli.CreateContext("status", "--output", "csv");

        context.Output.WriteList([new SampleLink("a" + OutputSamples.Esc, 1, null, true)], OutputSamples.LinkColumns);

        string name = terminal ? "a" + new string(TerminalText.Replacement, 1) : "a" + OutputSamples.Esc;
        Assert.Equal("Name,Clicks,Target\r\n" + name + ",1,\r\n", cli.Stdout);
    }

    [Fact]
    public void Csv_list_neutralizes_text_cells_and_keeps_the_headers()
    {
        Column<SampleLink>[] columns = [new("=Name", link => link.Name), new("Target", link => link.TargetUrl)];
        SampleLink[] links = [new("-2+3", 1, "ok;=x", true), new("@SUM(A1)", 2, " =1+1", false)];
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteList(links, columns);

        Assert.Equal("=Name,Target\r\n'-2+3,ok;'=x\r\n'@SUM(A1),' =1+1\r\n", capture.Stdout);
    }

    [Fact]
    public void Csv_list_writes_a_literal_column_as_it_is()
    {
        Column<SampleLink>[] columns = [new("name", link => link.Name), new("value", link => link.TargetUrl, Literal: true)];
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteList([new SampleLink("-5", 1, "-5", true)], columns);

        Assert.Equal("name,value\r\n'-5,-5\r\n", capture.Stdout);
    }

    [Fact]
    public void Csv_details_neutralize_every_value_but_the_literal_rows()
    {
        (string Label, string? Value)[] rows = [("name", "=1"), ("secret", "+AbC/12=="), ("note", "a;-b"), ("none", null)];
        using OutputCapture text = new(OutputFormat.Csv);
        using OutputCapture literal = new(OutputFormat.Csv);

        text.Writer.WriteDetails(OutputSamples.Tenant(), rows);
        literal.Writer.WriteDetails(OutputSamples.Tenant(), rows, literal: ["secret"]);

        Assert.Equal("name,secret,note,none\r\n'=1,'+AbC/12==,a;'-b,\r\n", text.Stdout);
        Assert.Equal("name,secret,note,none\r\n'=1,+AbC/12==,a;'-b,\r\n", literal.Stdout);
    }

    [Fact]
    public void Csv_object_keeps_json_numbers_and_booleans_and_neutralizes_json_strings()
    {
        JsonObject data = new()
        {
            ["amount"] = -5,
            ["rate"] = -12.5m,
            ["active"] = true,
            ["title"] = "=x",
            ["tags"] = new JsonArray("a", "-b"),
            ["nested"] = new JsonObject { ["k"] = "v;=1" },
            ["none"] = null,
        };
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteObject(data);

        Assert.Equal(
            "amount,rate,active,title,tags,nested,none\r\n"
                + "-5,-12.5,true,'=x,\"[\"\"a\"\",\"\"-b\"\"]\",\"{\"\"k\"\":\"\"v;'=1\"\"}\",\r\n",
            capture.Stdout);
    }

    [Fact]
    public void Csv_list_of_objects_neutralizes_every_string_member()
    {
        JsonArray data = new(new JsonObject { ["n"] = -1, ["s"] = "+cmd" }, new JsonObject { ["s"] = "x\n@y" });
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteObject(data);

        Assert.Equal("n,s\r\n-1,'+cmd\r\n,\"x\n'@y\"\r\n", capture.Stdout);
    }

    [Fact]
    public void Csv_on_a_terminal_neutralizes_first_and_then_replaces_the_carriage_return_once()
    {
        string r = new(TerminalText.Replacement, 1);
        SampleLink[] links = [new("\r=cmd", -5, null, true)];
        Column<SampleLink>[] columns =
        [
            new("Name", link => link.Name),
            new("Clicks", link => link.Clicks.ToString(System.Globalization.CultureInfo.InvariantCulture), Literal: true),
        ];

        string list = TerminalCsv(writer => writer.WriteList(links, columns));
        string details = TerminalCsv(writer => writer.WriteDetails(links[0], [("name", "\r=cmd"), ("secret", "\r=cmd")], ["secret"]));
        string data = TerminalCsv(writer => writer.WriteObject(new JsonObject { ["name"] = "\r=cmd", ["n"] = -5 }));

        Assert.Equal("Name,Clicks\r\n'" + r + "'=cmd,-5\r\n", list);
        Assert.Equal("name,secret\r\n'" + r + "'=cmd," + r + "=cmd\r\n", details);
        Assert.Equal("name,n\r\n'" + r + "'=cmd,-5\r\n", data);
    }

    [Fact]
    public void Csv_to_a_pipe_neutralizes_after_the_carriage_return_and_quotes_the_field()
    {
        using OutputCapture capture = new(OutputFormat.Csv);

        capture.Writer.WriteList([new SampleLink("\r=cmd", 1, null, true)], OutputSamples.LinkColumns);

        Assert.Equal("Name,Clicks,Target\r\n\"'\r'=cmd\",1,\r\n", capture.Stdout);
    }

    private static string TerminalCsv(Action<OutputWriter> write)
    {
        using StringWriter stdout = new(System.Globalization.CultureInfo.InvariantCulture);
        using StringWriter stderr = new(System.Globalization.CultureInfo.InvariantCulture);
        OutputWriter writer = new(
            ConsoleFactory.Create(stdout, colors: false),
            ConsoleFactory.Create(stderr, colors: false),
            OutputFormat.Csv,
            terminalCsv: true);

        write(writer);

        Assert.Equal(string.Empty, stderr.ToString());
        return stdout.ToString();
    }

    [Theory]
    [InlineData("Json")]
    [InlineData("Yaml")]
    [InlineData("Csv")]
    public void Machine_formats_send_status_lines_to_stderr(string formatName)
    {
        using OutputCapture capture = new(Enum.Parse<OutputFormat>(formatName));

        capture.Writer.Success("Saved.");
        capture.Writer.Info("Using profile default.");
        capture.Writer.Warning("The key expires tomorrow.");
        capture.Writer.Error(new CliError("Failed.", "Try again.", ExitCodes.ServerError), verbose: false, traceId: null);

        string[] expected =
        [
            "✓ Saved.",
            "· Using profile default.",
            "! The key expires tomorrow.",
            "✗ Failed.",
            "  Try again.",
        ];
        Assert.Equal(string.Empty, capture.Stdout);
        Assert.Equal(expected, capture.StderrLines);
    }

    [Theory]
    [InlineData("Json")]
    [InlineData("Yaml")]
    [InlineData("Csv")]
    public void Machine_formats_never_carry_escape_sequences_on_stdout(string formatName)
    {
        using OutputCapture capture = new(Enum.Parse<OutputFormat>(formatName), colors: true);

        capture.Writer.WriteList(OutputSamples.Links(), OutputSamples.LinkColumns);
        capture.Writer.WriteObject(OutputSamples.Tenant());
        capture.Writer.Success("Saved.");

        Assert.DoesNotContain(OutputSamples.Esc, capture.Stdout, StringComparison.Ordinal);
        Assert.Contains("Saved.", capture.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Json")]
    [InlineData("Yaml")]
    [InlineData("Csv")]
    public void Headings_checklists_and_copyable_rows_write_nothing_in_the_machine_formats(string formatName)
    {
        using OutputCapture capture = new(Enum.Parse<OutputFormat>(formatName), colors: true);
        ChecklistItem[] setup = ChecklistSamples.Setup();

        capture.Writer.WriteHeading("Kyberware CLI 1.0.0-a1", "· kyberware.example.com · workspace Default");
        capture.Writer.WriteChecklist("Setup", "2 of 5 done", setup, ChecklistLayout.For(setup));
        capture.Writer.WriteCopyable("DNS record", [("Value", ChecklistSamples.TxtValue)]);
        capture.Writer.WriteCopyable(null, [("Key", "kybsdk_SdKy1234_secret")]);

        Assert.Equal(string.Empty, capture.Stdout);
        Assert.Equal(string.Empty, capture.Stderr);
    }
}
