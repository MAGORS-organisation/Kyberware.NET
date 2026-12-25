using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary>The rows of a Firebase Dynamic Links export are read and checked before any request.</summary>
public sealed class FirebaseExportReaderTests
{
    [Fact]
    public void An_unknown_column_and_a_missing_documented_column_are_both_named()
    {
        FirebaseExport export = FirebaseExportReader.Read("Clicks,Short link,link,,Social title (st)\n9,https://a.page.link/x1,https://a.example/,,Hi\n");

        Assert.Equal(["Clicks", "column 4"], export.UnknownColumns);
        string[] present = ["Short link", "Deep link (link)", "Social title (st)"];
        Assert.Equal(FirebaseTestSupport.DocumentedNames.Except(present), export.MissingColumns.Select(FirebaseFields.Name));
        FirebaseRow row = Assert.Single(export.Rows);
        Assert.True(row.Row.IsPending);
        Assert.Equal("Hi", row[FirebaseField.SocialTitle]);
        Assert.Null(row[FirebaseField.LinkName]);
    }

    [Theory]
    [InlineData("Deep link (link),Link name", "The file has no column \"Short link\".")]
    [InlineData("Short link,Link name", "The file has no column \"Deep link (link)\".")]
    [InlineData("target_url,slug", "The file has no column \"Short link\".")]
    [InlineData("", "The file has no column \"Short link\".")]
    public void A_file_without_short_link_or_deep_link_is_refused(string header, string message)
    {
        CliException refused = Assert.Throws<CliException>(() => FirebaseExportReader.Read(header + "\na,b\n"));

        Assert.Equal(ExitCodes.Usage, refused.ExitCode);
        Assert.Equal(message, refused.Message);
        Assert.Equal("Give a CSV file of the Firebase Dynamic Links export as Google Takeout wrote it.", refused.Hint);
    }

    [Theory]
    [InlineData(";", "semicolons")]
    [InlineData("\t", "tabs")]
    public void A_file_with_another_separator_is_refused_with_the_name_of_the_separator(string separator, string name)
    {
        // The last column can end with a parameter in brackets, and the whole header then reads as that one field.
        foreach (string[] header in new[] { FirebaseTestSupport.DocumentedNames.ToArray(), ["Short link", "Deep link (link)"] })
        {
            string text = string.Join(separator, header) + "\n" + string.Join(separator, header.Select(_ => "x")) + "\n";

            CliException refused = Assert.Throws<CliException>(() => FirebaseExportReader.Read(text));

            Assert.Equal(ExitCodes.Usage, refused.ExitCode);
            Assert.Equal("The values of the file are separated by " + name + ", not by commas.", refused.Message);
            Assert.Equal("Save the file with commas between the values.", refused.Hint);
        }
    }

    [Fact]
    public void A_file_with_a_field_twice_is_refused()
    {
        CliException refused = Assert.Throws<CliException>(() => FirebaseExportReader.Read("Short link,Deep link,link\n"));

        Assert.Equal(ExitCodes.Usage, refused.ExitCode);
        Assert.Equal("The columns \"Deep link\" and \"link\" are the same field, Deep link (link).", refused.Message);
    }

    [Fact]
    public void Two_rows_with_one_short_link_are_refused()
    {
        string text = FirebaseTestSupport.Export(FirebaseTestSupport.Row(), FirebaseTestSupport.Row((FirebaseField.LinkName, "Again")));

        CliException refused = Assert.Throws<CliException>(() => FirebaseExportReader.Read(text));

        Assert.Equal(ExitCodes.Usage, refused.ExitCode);
        Assert.Equal("ref \"https://example.page.link/abcd\" appears on rows 2 and 3.", refused.Message);
    }

    [Theory]
    [InlineData("https://example.page.link/aBcD", "example.page.link", "", "abcd")]
    [InlineData("example.page.link/aBcD", "example.page.link", "", "abcd")]
    [InlineData("http://Links.Example.com/share/Spring_Sale-1/", "links.example.com", "share", "spring_sale-1")]
    [InlineData("https://links.example.com/a/b/download", "links.example.com", "a/b", "download")]
    public void The_ref_is_the_short_link_and_the_slug_is_its_last_path_part_in_lower_case(
        string shortLink,
        string host,
        string prefix,
        string slug)
    {
        FirebaseRow row = FirebaseTestSupport.Read((FirebaseField.ShortLink, shortLink));

        Assert.True(row.Row.IsPending);
        Assert.Equal(2, row.Row.Number);
        Assert.Equal(shortLink, row.Row.Ref);
        Assert.Equal((host, prefix, slug), (row.Host, row.PathPrefix, row.Slug));
    }

    [Theory]
    [InlineData("Short link", "", "The row has no Short link.")]
    [InlineData("Short link", "https://example.page.link/", "The Short link is not an http or https address with a slug.")]
    [InlineData("Short link", "ftp://example.page.link/abcd", "The Short link is not an http or https address with a slug.")]
    [InlineData("Short link", "https://example.page.link/abcd?x=1", "The Short link is not an http or https address with a slug.")]
    [InlineData("Short link", "https://example.page.link/abcd#x", "The Short link is not an http or https address with a slug.")]
    [InlineData("Short link", "not an address", "The Short link is not an http or https address with a slug.")]
    [InlineData("Short link", "https://example.page.link/x.y", "The Short link ends with \"x.y\", which cannot be a slug. A slug has at most 64 letters, digits, hyphens and underscores.")]
    [InlineData("Short link", "https://example.page.link/%C5%A1aty", "The Short link ends with \"šaty\", which cannot be a slug. A slug has at most 64 letters, digits, hyphens and underscores.")]
    [InlineData("Deep link (link)", "", "The row has no Deep link (link).")]
    [InlineData("Deep link (link)", "/product/42", "The Deep link (link) is not an absolute http or https URL.")]
    [InlineData("Deep link (link)", "shop://product/42", "The Deep link (link) is not an absolute http or https URL.")]
    [InlineData("Android package name (apn)", "shop", "\"shop\" is not an Android package name (apn).")]
    [InlineData("iOS bundle ID (ibi)", "com.example.shop;id", "\"com.example.shop;id\" is not an iOS bundle ID (ibi).")]
    [InlineData("iOS app store ID (isi)", "shop", "The value \"shop\" of iOS app store ID (isi) is not a number.")]
    [InlineData("Archived?", "maybe", "The value \"maybe\" of Archived? is not true or false.")]
    [InlineData("Enable forced redirect? (efr)", "2", "The value \"2\" of Enable forced redirect? (efr) is not true or false.")]
    [InlineData("Archived?", "\u202Eon", "The value \"\uFFFDon\" of Archived? is not true or false.")]
    public void A_row_that_cannot_be_used_is_invalid_and_says_why(string column, string value, string message)
    {
        Assert.True(FirebaseFields.TryMatch(column, out FirebaseField field));
        string text = FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((field, value)),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/good")));

        FirebaseExport export = FirebaseExportReader.Read(text);

        ImportRowResult refused = export.Rows[0].Row.ToResult();
        Assert.Equal((2, "invalid", "local", message), (refused.Row, refused.Status, refused.Error, refused.Detail));
        Assert.Equal(column == "Short link" && value.Length == 0 ? "row-2" : export.Rows[0][FirebaseField.ShortLink], refused.Ref);
        Assert.False(export.Rows[0].IsUsable);
        Assert.True(export.Rows[1].Row.IsPending);
        Assert.True(export.Rows[1].IsUsable);
    }

    [Fact]
    public void A_record_with_another_number_of_values_is_invalid_and_a_blank_line_is_skipped()
    {
        FirebaseExport export = FirebaseExportReader.Read("Short link,link\n\nhttps://a.page.link/x1\nhttps://a.page.link/x2,https://a.example/\n");

        Assert.Equal([3, 4], export.Rows.Select(row => row.Row.Number));
        Assert.Equal("The row has 1 values, but the header has 2 columns.", export.Rows[0].Row.Detail);
        Assert.True(export.Rows[1].Row.IsPending);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("Yes", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    [InlineData("no", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    public void Flags_take_true_false_yes_no_1_0_and_nothing_else(string value, bool expected)
    {
        FirebaseRow row = FirebaseTestSupport.Read((FirebaseField.Archived, value), (FirebaseField.ForcedRedirect, value));

        Assert.True(row.IsUsable);
        Assert.Equal((expected, expected), (row.Archived, row.ForcedRedirect));
    }

    [Fact]
    public void Cells_keep_a_leading_apostrophe()
    {
        // Kyberware puts a ' before a formula in its own CSV output and removes it when it reads the file
        // back. Google did not write this one, so it belongs to the text.
        FirebaseRow row = FirebaseTestSupport.Read((FirebaseField.LinkName, " '-50% off "));

        Assert.Equal("'-50% off", row[FirebaseField.LinkName]);
    }

    [Fact]
    public void An_empty_file_holds_no_rows() => Assert.Empty(FirebaseExportReader.Read(string.Empty).Rows);
}
