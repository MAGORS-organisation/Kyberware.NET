using CsCheck;

using Kyberware.Edge.Rendering;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The language of a page is a function of the <c>Accept-Language</c> header and of nothing else. The
/// header is untrusted, so the tests cover what browsers send, what the standard allows, and what
/// neither of them ever sends.
/// </summary>
public sealed class PageLanguageTests
{
    [Theory]
    [InlineData("en-GB,en;q=0.9", "en")]
    [InlineData("sk-SK,sk;q=0.9,en-US;q=0.8,en;q=0.7", "sk")]
    [InlineData("cs-CZ,cs;q=0.9", "cs")]
    [InlineData("de-DE,de;q=0.9", "de")]
    [InlineData("sk", "sk")]
    public void Select_HeaderOfABrowser_GivesItsLanguage(string header, string expected) =>
        Assert.Equal(expected, Select(header));

    [Theory]
    [InlineData("de-AT", "de")]
    [InlineData("de-Latn-CH-1996", "de")]
    [InlineData("SK-sk", "sk")]
    public void Select_RegionScriptAndCase_DoNotMatter(string header, string expected) =>
        Assert.Equal(expected, Select(header));

    [Theory]
    [InlineData("en;q=0.5,sk;q=0.9", "sk")]
    [InlineData("hu-HU,hu;q=0.9,de;q=0.4,en;q=0.3", "de")]
    [InlineData("fr, cs;q=0.301, sk;q=0.3", "cs")]
    [InlineData("en;q=0.1, de", "de")]
    public void Select_TheHighestWeightWins_WhateverTheOrder(string header, string expected) =>
        Assert.Equal(expected, Select(header));

    [Theory]
    [InlineData("cs,sk", "cs")]
    [InlineData("sk;q=0.8,cs;q=0.80", "sk")]
    public void Select_OfEqualWeights_TheFirstOneWins(string header, string expected) =>
        Assert.Equal(expected, Select(header));

    [Theory]
    [InlineData("sk;q=0,cs;q=0.1", "cs")]
    [InlineData("sk;q=0.000", "en")]
    public void Select_AWeightOfZero_RefusesTheLanguage(string header, string expected) =>
        Assert.Equal(expected, Select(header));

    [Theory]
    [InlineData("*", "en")]
    [InlineData("*;q=0.5", "en")]
    [InlineData("sk;q=0.4,*;q=0.5", "en")]
    [InlineData("sk,*;q=0.5", "sk")]
    public void Select_TheWildcard_MeansTheDefault(string header, string expected) =>
        Assert.Equal(expected, Select(header));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ,")]
    [InlineData("pl-PL,pl;q=0.9")]

    // Languages of their own whose code only starts like a supported one, and the three-letter codes.
    [InlineData("den")]
    [InlineData("skr")]
    [InlineData("csb")]
    [InlineData("slk")]
    [InlineData("-sk")]
    public void Select_NoLanguageOfThePages_GivesEnglish(string? header) =>
        Assert.Equal("en", Select(header));

    [Theory]
    [InlineData("sk;q=1.5")]
    [InlineData("sk;q=-1")]
    [InlineData("sk;q=1e0")]
    [InlineData("sk;q=NaN")]
    [InlineData("sk;q=Infinity")]
    [InlineData("sk;q=")]
    [InlineData("sk;")]
    [InlineData("sk;level=1")]
    public void Select_AnEntryWithAnUnreadableWeight_IsSkippedAndTheRestCounts(string unreadable)
    {
        Assert.Equal("en", Select(unreadable));
        Assert.Equal("cs", Select(unreadable + ",cs;q=0.1"));
    }

    [Fact]
    public void Select_WhiteSpaceAndACapitalQ_AreAllowed() =>
        Assert.Equal("sk", Select(" en ; q=0.1 ,\tsk ; Q=0.9 "));

    [Fact]
    public void Select_ADecimalCommaInTheWeights_StillGivesTheFirstLanguage() =>
        Assert.Equal("sk", Select("sk-SK,sk;q=0,9,en;q=0,8"));

    [Fact]
    public void Select_TheHeaderCountsUpToItsLimit()
    {
        string padding = new(',', PageLanguage.MaxHeaderLength - 2);

        Assert.Equal("sk", Select(padding + "sk"));
        Assert.Equal("en", Select(padding + "  sk"));
    }

    /// <summary>Any text gives one of the languages: no exception, no null.</summary>
    [Fact]
    public void Select_AnyHeader_GivesOneOfTheLanguages() =>
        Gen.String["skcsdenq=;,-*.019 \t\0Ω"].Sample(header => Languages().Contains(Select(header)));

    [Fact]
    public void Select_AllocatesNothing()
    {
        const string header = "fr-FR,fr;q=0.9,sk;q=0.8,en;q=0.7";
        _ = PageLanguage.Select(header);

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1_000; i++)
        {
            _ = PageLanguage.Select(header);
        }

        // One object for each call would be at least 24 000 bytes.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000);
    }

    private static string[] Languages() => [.. PageLanguage.All.ToArray().Select(static strings => strings.LanguageTag)];

    private static string Select(string? header) => PageLanguage.Select(header).LanguageTag;
}
