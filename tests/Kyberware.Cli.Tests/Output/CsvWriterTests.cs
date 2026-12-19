using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class CsvWriterTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line1\nline2", "\"line1\nline2\"")]
    [InlineData("line1\r\nline2", "\"line1\r\nline2\"")]
    [InlineData(" padded ", "\" padded \"")]
    [InlineData("https://a.example/?a=1&b=2", "https://a.example/?a=1&b=2")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Fields_are_quoted_only_when_needed(string? value, string expected)
    {
        Assert.Equal(expected, CsvWriter.FormatField(value));
    }

    [Fact]
    public void List_has_a_header_row_and_every_record_ends_with_crlf()
    {
        string csv = CsvWriter.Write(OutputSamples.Links(), OutputSamples.LinkColumns);

        Assert.Equal("Name,Clicks,Target\r\nalpha,12,https://a.example/?a=1&b=2\r\nb,12345,\r\n", csv);
    }

    [Fact]
    public void Headers_are_quoted_like_fields()
    {
        Column<SampleLink>[] columns = [new("Clicks, total", link => link.Name)];

        Assert.Equal("\"Clicks, total\"\r\nalpha\r\nb\r\n", CsvWriter.Write(OutputSamples.Links(), columns));
    }

    [Fact]
    public void Rows_with_quotes_and_line_breaks_round_trip_as_one_field_each()
    {
        string?[] row = ["He said \"go\"", "two\nlines", null];

        string csv = CsvWriter.Write(["a", "b", "c"], [row]);

        Assert.Equal("a,b,c\r\n\"He said \"\"go\"\"\",\"two\nlines\",\r\n", csv);
    }

    [Theory]
    [InlineData("=1", "'=1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@x", "'@x")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\rx", "'\rx")]
    [InlineData("   =x", "'   =x")]
    [InlineData(" +x", "' +x")]
    [InlineData("  -x", "'  -x")]
    [InlineData(" @x", "' @x")]
    [InlineData("  x", "  x")]
    [InlineData("   ", "   ")]
    [InlineData("", "")]
    [InlineData("x=1", "x=1")]
    public void NeutralizeFormula_follows_the_server_rule(string value, string expected) =>
        Assert.Equal(expected, CsvWriter.NeutralizeFormula(value));

    [Fact]
    public void NeutralizeFormula_leaves_a_value_that_already_starts_with_a_quote_alone() =>
        Assert.Equal("'=x", CsvWriter.NeutralizeFormula("'=x"));

    [Theory]
    [InlineData("=1")]
    [InlineData("\rx")]
    [InlineData("  -x")]
    [InlineData("plain")]
    [InlineData("")]
    public void NeutralizeFormula_is_idempotent(string value)
    {
        string once = CsvWriter.NeutralizeFormula(value);

        Assert.Equal(once, CsvWriter.NeutralizeFormula(once));
    }

    [Theory]
    [InlineData("a;=b", "a;'=b")]
    [InlineData("x\n-1", "x\n'-1")]
    [InlineData("-a;b", "'-a;b")]
    [InlineData("a; =b", "a;' =b")]
    [InlineData("ok;=x", "ok;'=x")]
    [InlineData("x;=1+1;", "x;'=1+1;")]
    [InlineData("x\r=1", "x\r'=1")]
    [InlineData("x\r\n@1", "x\r\n'@1")]
    [InlineData("\r=cmd", "'\r'=cmd")]
    [InlineData("a;\r=x", "a;'\r'=x")]
    [InlineData("=1;+2;-3;@4", "'=1;'+2;'-3;'@4")]
    [InlineData("a;;-b", "a;;'-b")]
    [InlineData("q4;sale", "q4;sale")]
    [InlineData("1+1=2; 3-1=2", "1+1=2; 3-1=2")]
    [InlineData("a;", "a;")]
    [InlineData("", "")]
    public void NeutralizeCell_neutralizes_the_start_and_every_part_after_a_semicolon_or_a_line_break(string value, string expected) =>
        Assert.Equal(expected, CsvWriter.NeutralizeCell(value));

    // Measured with Excel opening the file by a double-click in a ';' locale: a part that begins with one '"' (doubled
    // in the file) followed by a formula start runs as a formula; two or more quotes, or a space before the quote,
    // leave text. A tab before the quote is a formula start of its own.
    [Theory]
    [InlineData("a;\"=b", "a;'\"=b")]
    [InlineData("x;\"=1+1;", "x;'\"=1+1;")]
    [InlineData("x;\"+1+1", "x;'\"+1+1")]
    [InlineData("x\n\"=1", "x\n'\"=1")]
    [InlineData("x\r\"-1", "x\r'\"-1")]
    [InlineData("x\r\n\"@1", "x\r\n'\"@1")]
    [InlineData("x;\" =1", "x;'\" =1")]
    [InlineData("x;\"\t1", "x;'\"\t1")]
    [InlineData("\"=1", "'\"=1")]
    [InlineData("x;\"\"=b", "x;\"\"=b")]
    [InlineData("x;\"\"\"=b", "x;\"\"\"=b")]
    [InlineData("x; \"=b", "x; \"=b")]
    [InlineData("x;\t\"=b", "x;'\t\"=b")]
    [InlineData("x;\"a\"=b", "x;\"a\"=b")]
    [InlineData("x;\"", "x;\"")]
    [InlineData("say \"hi\"", "say \"hi\"")]
    public void NeutralizeCell_also_neutralizes_one_double_quote_before_a_formula_start(string value, string expected) =>
        Assert.Equal(expected, CsvWriter.NeutralizeCell(value));

    [Fact]
    public void A_double_quote_before_a_formula_after_a_semicolon_gets_its_quote_in_the_file()
    {
        string csv = CsvWriter.Write(["details"], [["x;\"=1+1;"], ["x\n\"=1+1;"]]);

        Assert.Equal("details\r\n\"x;'\"\"=1+1;\"\r\n\"x\n'\"\"=1+1;\"\r\n", csv);
    }

    [Theory]
    [InlineData("a;=b")]
    [InlineData("\r=cmd")]
    [InlineData("=1;+2;-3;@4")]
    [InlineData("x\r\n @1")]
    [InlineData("a;\"=b")]
    [InlineData("x\n\"=1")]
    [InlineData("\"=1")]
    [InlineData("plain")]
    [InlineData("")]
    public void NeutralizeCell_is_idempotent(string value)
    {
        string once = CsvWriter.NeutralizeCell(value);

        Assert.Equal(once, CsvWriter.NeutralizeCell(once));
    }

    [Fact]
    public void NeutralizeCell_returns_a_value_without_formula_starts_as_it_is()
    {
        const string value = "Autumn sale; 20% off";

        Assert.Same(value, CsvWriter.NeutralizeCell(value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain")]
    [InlineData("-50% off")]
    [InlineData("-sale")]
    [InlineData("-a;b")]
    [InlineData("a;-b")]
    [InlineData(" =x")]
    [InlineData("  -x")]
    [InlineData("a;=b")]
    [InlineData("a; =b")]
    [InlineData("=1;+2;-3;@4")]
    [InlineData("x;=1+1;")]
    [InlineData("x\n-1")]
    [InlineData("x\r=1")]
    [InlineData("x\r\n=1")]
    [InlineData("x\n\n-1")]
    [InlineData("\r=cmd")]
    [InlineData("\t=cmd")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData(";")]
    [InlineData(";;=")]
    [InlineData("   ")]
    [InlineData("-")]
    [InlineData("1+1=2")]
    [InlineData("it's")]
    [InlineData("'quoted'")]
    [InlineData("a;'b")]
    [InlineData("a;\"=b")]
    [InlineData("x;\"=1+1;")]
    [InlineData("x\n\"=1")]
    [InlineData("x\r\n\"@1")]
    [InlineData("\"=1")]
    [InlineData("x;\"\"=b")]
    [InlineData("x; \"=b")]
    [InlineData("say \"hi\"")]
    [InlineData("x;\"")]
    [InlineData("\"")]
    public void RestoreCell_undoes_NeutralizeCell(string value) =>
        Assert.Equal(value, CsvWriter.RestoreCell(CsvWriter.NeutralizeCell(value)));

    [Theory]
    [InlineData("'=x", "=x")]
    [InlineData("a;' -x", "a; -x")]
    [InlineData("'abc", "'abc")]
    [InlineData("x;'y", "x;'y")]
    [InlineData("a;'\"=b", "a;\"=b")]
    [InlineData("'\"=1", "\"=1")]
    [InlineData("x;'\"\"=b", "x;'\"\"=b")]
    [InlineData("x;'\"a", "x;'\"a")]
    public void RestoreCell_removes_a_quote_only_before_a_formula_start(string value, string expected) =>
        Assert.Equal(expected, CsvWriter.RestoreCell(value));

    [Fact]
    public void A_cell_is_neutralized_unless_it_is_literal()
    {
        Assert.Null(CsvWriter.Cell(null));
        Assert.Null(CsvWriter.Cell(null, literal: true));
        Assert.Equal(string.Empty, CsvWriter.Cell(string.Empty));
        Assert.Equal("'-5", CsvWriter.Cell("-5"));
        Assert.Equal("-5", CsvWriter.Cell("-5", literal: true));
        Assert.Equal("+AbC/12==", CsvWriter.Cell("+AbC/12==", literal: true));
    }

    [Fact]
    public void A_list_neutralizes_text_cells_and_keeps_headers_and_literal_columns()
    {
        Column<string[]>[] columns =
        [
            new("=h", row => row[0]),
            new("value", row => row[1], AlignRight: true, Literal: true),
        ];
        string[][] items = [["-5", "-5"], ["'=a,b", "-12.5"]];

        string csv = CsvWriter.Write(items, columns);

        Assert.Equal("=h,value\r\n'-5,-5\r\n\"'=a,b\",-12.5\r\n", csv);
    }

    [Fact]
    public void Rows_neutralize_text_cells_and_keep_headers_and_literal_columns()
    {
        string?[][] rows = [["-5", "-5"], ["'=a,b", "-12.5"], [null, null]];

        string literal = CsvWriter.Write(["=h", "value"], rows, [false, true]);
        string text = CsvWriter.Write(["=h", "value"], rows);

        Assert.Equal("=h,value\r\n'-5,-5\r\n\"'=a,b\",-12.5\r\n,\r\n", literal);
        Assert.Equal("=h,value\r\n'-5,'-5\r\n\"'=a,b\",'-12.5\r\n,\r\n", text);
    }

    [Fact]
    public void Literal_marks_must_name_every_column() =>
        Assert.Throws<ArgumentException>("literal", () => CsvWriter.Write(["a", "b"], [["1", "2"]], [true]));
}
