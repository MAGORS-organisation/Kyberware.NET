using System.Reflection;
using System.Text.RegularExpressions;

using Kyberware.Edge.Rendering;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The compiler refuses a language that lacks a text. These tests refuse what the compiler cannot see: an
/// empty text, an English text that nobody translated, and a placeholder that a translation lost.
/// </summary>
public sealed partial class PageStringsTests
{
    /// <summary>The only translations that are the same word as the English text.</summary>
    private static readonly string[] SameAsEnglish =
    [
        "de." + nameof(PageStrings.ClaimCodeAccessiblePrefix),
        "de." + nameof(PageStrings.SupportLabel),
    ];

    private static readonly PropertyInfo[] Texts =
    [
        .. typeof(PageStrings)
            .GetProperties(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(static property => property.PropertyType == typeof(string)
                && property.Name != nameof(PageStrings.LanguageTag)),
    ];

    public static TheoryData<string> Tags() => [.. PageLanguage.All.ToArray().Select(static strings => strings.LanguageTag)];

    [Fact]
    public void ThePages_HaveFourLanguagesAndEnglishIsTheDefault()
    {
        Assert.Equal(["en", "sk", "cs", "de"], PageLanguage.All.ToArray().Select(static strings => strings.LanguageTag));
        Assert.Same(PageStrings.English, PageLanguage.Default);

        // The reflection below must see the texts, or the other tests pass without a check.
        Assert.True(Texts.Length > 40, $"Only {Texts.Length} texts were found.");
    }

    [Theory]
    [MemberData(nameof(Tags))]
    public void EveryText_IsThereAndHasNoSpaceAroundIt(string tag)
    {
        foreach (PropertyInfo text in Texts)
        {
            string value = Read(tag, text);

            Assert.False(string.IsNullOrWhiteSpace(value), tag + "." + text.Name + " is empty.");
            Assert.Equal(value.Trim(), value);
        }
    }

    [Theory]
    [MemberData(nameof(Tags))]
    public void EveryText_KeepsThePlaceholdersOfTheEnglishOne(string tag)
    {
        foreach (PropertyInfo text in Texts)
        {
            Assert.True(
                Placeholders(Read("en", text)).SequenceEqual(Placeholders(Read(tag, text))),
                tag + "." + text.Name + " does not have the placeholders of the English text.");
        }
    }

    [Fact]
    public void ATranslation_IsNotTheEnglishText()
    {
        string[] untranslated =
        [
            .. PageLanguage.All[1..].ToArray().SelectMany(static strings => Texts
                .Where(text => Read(strings.LanguageTag, text) == Read("en", text))
                .Select(text => strings.LanguageTag + "." + text.Name)),
        ];

        Assert.Equal(SameAsEnglish, untranslated);
    }

    private static string Read(string tag, PropertyInfo text) =>
        (string)text.GetValue(PageLanguage.All.ToArray().Single(strings => strings.LanguageTag == tag))!;

    private static string[] Placeholders(string value) =>
        [.. Placeholder().Matches(value).Select(static match => match.Value)];

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Placeholder();
}
