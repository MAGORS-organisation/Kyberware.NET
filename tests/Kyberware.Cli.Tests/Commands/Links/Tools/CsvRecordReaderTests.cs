using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

public sealed class CsvRecordReaderTests
{
    [Fact]
    public void Records_end_at_crlf_or_lf_and_a_final_line_break_adds_no_record()
    {
        List<string[]> records = CsvRecordReader.ReadAll("a,b\r\nc,d\ne,f\n");

        Assert.Equal(new[] { new[] { "a", "b" }, new[] { "c", "d" }, new[] { "e", "f" } }, records);
    }

    [Fact]
    public void Quoted_fields_hold_commas_line_breaks_and_doubled_quotes()
    {
        List<string[]> records = CsvRecordReader.ReadAll("\"a,1\",\"say \"\"hi\"\"\",\"two\r\nlines\"\nlast,\"\"");

        Assert.Equal(new[] { new[] { "a,1", "say \"hi\"", "two\r\nlines" }, new[] { "last", string.Empty } }, records);
    }

    [Fact]
    public void A_blank_line_is_a_record_with_one_empty_field_and_a_trailing_comma_an_empty_field()
    {
        List<string[]> records = CsvRecordReader.ReadAll("a\n\nb,\n");

        Assert.Equal(new[] { new[] { "a" }, new[] { string.Empty }, new[] { "b", string.Empty } }, records);
    }

    [Fact]
    public void A_quote_inside_an_unquoted_field_is_text()
    {
        string[] record = Assert.Single(CsvRecordReader.ReadAll("5\" screen,x"));

        Assert.Equal(new[] { "5\" screen", "x" }, record);
    }

    [Fact]
    public void An_empty_text_has_no_records()
    {
        Assert.Empty(CsvRecordReader.ReadAll(string.Empty));
    }

    [Fact]
    public void A_quoted_value_that_is_never_closed_is_refused()
    {
        CliException error = Assert.Throws<CliException>(() => CsvRecordReader.ReadAll("a,b\n\"open,c\nd"));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Record 2 of the CSV file opens a quoted value that is never closed.", error.Message);
    }
}
