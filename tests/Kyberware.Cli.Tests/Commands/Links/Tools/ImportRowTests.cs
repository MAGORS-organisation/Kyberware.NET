using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary>What the result of an import row says about it.</summary>
public sealed class ImportRowTests
{
    [Theory]
    [InlineData("created", null, "Note.")]
    [InlineData("created", "Detail.", "Detail. Note.")]
    [InlineData("skipped", null, "Note.")]
    [InlineData("skipped", "Detail.", "Detail. Note.")]
    [InlineData("valid", null, "Note.")]
    [InlineData("failed", null, null)]
    [InlineData("failed", "Detail.", "Detail.")]
    [InlineData("invalid", "Detail.", "Detail.")]
    [InlineData("unknown", "Detail.", "Detail.")]
    [InlineData("not_sent", "Detail.", "Detail.")]
    [InlineData(null, null, null)]
    public void A_note_is_shown_only_for_a_link_that_exists_or_can_be_created(string? status, string? detail, string? expected)
    {
        ImportRow row = new(2) { Status = status, Detail = detail, Note = "Note." };

        Assert.Equal(expected, row.ToResult().Detail);
    }

    [Theory]
    [InlineData("created")]
    [InlineData("skipped")]
    public void A_row_without_a_note_shows_its_detail_only(string status)
    {
        Assert.Equal("Detail.", new ImportRow(2) { Status = status, Detail = "Detail." }.ToResult().Detail);
        Assert.Null(new ImportRow(2) { Status = status }.ToResult().Detail);
    }
}
