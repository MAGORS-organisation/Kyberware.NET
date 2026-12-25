using Kyberware.Analytics.Postgres;

using Xunit;

namespace Kyberware.UnitTests.Analytics;

/// <summary>A caller that asks for a file format gets this format or an error, never a different file.</summary>
public sealed class AnalyticsExportFormatsTests
{
    [Theory]
    [InlineData(null, "csv")]
    [InlineData(" ", "csv")]
    [InlineData("csv", "csv")]
    [InlineData(" Parquet ", "parquet")]
    public void TryResolve_SupportedOrBlank_GivesTheCanonicalName(string? requested, string expected)
    {
        Assert.True(AnalyticsExportFormats.TryResolve(requested, out string? format));
        Assert.Equal(expected, format);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("csv,parquet")]
    public void TryResolve_Unknown_IsRefused(string requested)
    {
        Assert.False(AnalyticsExportFormats.TryResolve(requested, out string? format));
        Assert.Null(format);
    }
}
