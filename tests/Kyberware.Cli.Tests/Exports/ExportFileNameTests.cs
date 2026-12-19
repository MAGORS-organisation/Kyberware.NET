using Kyberware.Cli.Exports;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Exports;

public sealed class ExportFileNameTests
{
    private const string Suggested = "kyberware-export-acme-20261205171203.zip";

    private const string Fallback = "kyberware-export-20261201120000.zip";

    /// <summary>2026-12-01 12:00:00 UTC, written in another zone: the fallback name is in UTC.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 13, 0, 0, TimeSpan.FromHours(1));

    [Fact]
    public void The_default_name_is_the_one_the_server_suggests()
    {
        Assert.Equal(Suggested, ExportFileName.Default(Suggested, Now));
        Assert.Equal("Export.ZIP", ExportFileName.Default("Export.ZIP", Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("git.cmd")]
    [InlineData("export.tar")]
    [InlineData("export.zip.exe")]
    [InlineData(".hidden.zip")]
    [InlineData("../export.zip")]
    [InlineData("back ups.zip")]
    [InlineData("nul.zip")]
    [InlineData("ｅxport.zip")]
    public void An_unsafe_or_missing_name_falls_back_on_one_with_the_time_in_utc(string? suggested)
    {
        Assert.Equal(Fallback, ExportFileName.Default(suggested, Now));
    }

    [Fact]
    public void A_name_of_129_characters_falls_back()
    {
        string suggested = new string('a', 125) + ".zip";

        Assert.Equal(Fallback, ExportFileName.Default(suggested, Now));
        Assert.Equal(suggested[1..], ExportFileName.Default(suggested[1..], Now));
    }

    [Fact]
    public void Without_o_the_archive_goes_into_the_current_directory_under_the_default_name()
    {
        Assert.Equal(Suggested, ExportFileName.Target(null, Suggested, Now));
        Assert.Equal(Fallback, ExportFileName.Target(null, null, Now));
    }

    [Fact]
    public void A_file_is_used_as_typed()
    {
        using ScratchDirectory scratch = new();
        string file = Path.Combine(scratch.FullPath, "nightly.zip");

        Assert.Equal(file, ExportFileName.Target(file, Suggested, Now));
        string missing = Path.Combine(scratch.FullPath, "no-such-folder");
        Assert.Equal(missing, ExportFileName.Target(missing, Suggested, Now));
        Assert.False(ExportFileName.NamesDirectory(file));
    }

    [Fact]
    public void An_existing_directory_gets_the_default_name_inside()
    {
        using ScratchDirectory scratch = new();

        Assert.True(ExportFileName.NamesDirectory(scratch.FullPath));
        Assert.Equal(Path.Combine(scratch.FullPath, Suggested), ExportFileName.Target(scratch.FullPath, Suggested, Now));
        Assert.Equal(Path.Combine(scratch.FullPath, Fallback), ExportFileName.Target(scratch.FullPath, "git.cmd", Now));
    }

    [Fact]
    public void A_trailing_slash_names_a_directory_on_every_system()
    {
        Assert.True(ExportFileName.NamesDirectory("backups/"));
        Assert.Equal("backups/" + Suggested, ExportFileName.Target("backups/", Suggested, Now));
    }

    [Fact]
    public void A_trailing_backslash_names_a_directory_on_windows_only()
    {
        Assert.Equal(OperatingSystem.IsWindows(), ExportFileName.NamesDirectory("backups\\"));
        string expected = OperatingSystem.IsWindows() ? "backups\\" + Suggested : "backups\\";
        Assert.Equal(expected, ExportFileName.Target("backups\\", Suggested, Now));
    }

    [Fact]
    public void The_extension_is_that_of_a_zip_archive()
    {
        Assert.Equal(".zip", ExportFileName.Extension);
    }
}
