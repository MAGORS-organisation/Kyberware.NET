using System.Reflection;
using System.Text.RegularExpressions;

using Kyberware.Edge.Rendering;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The compiler refuses a language that lacks a text. These tests refuse what the compiler cannot see: an
/// empty text, a text of another language, a placeholder that a translation lost, and a space at which a
/// line must not end.
/// </summary>
public sealed partial class PageStringsTests
{
    /// <summary>The only words that two languages share.</summary>
    private static readonly string[] SharedWords =
    [
        "en, de: " + nameof(PageStrings.ClaimCodeAccessiblePrefix),
        "en, de: " + nameof(PageStrings.SupportLabel),
        "sk, cs: " + nameof(PageStrings.ClaimCodeAccessiblePrefix),
        "sk, cs: " + nameof(PageStrings.SupportLabel),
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

    /// <summary>
    /// Compares every pair and not only each translation with the English text: a Czech text in the Slovak
    /// file is easy to miss, and the visitor would agree to a consent text in the wrong language.
    /// </summary>
    [Fact]
    public void NoText_IsTheSameInTwoLanguages()
    {
        string[] tags = [.. PageLanguage.All.ToArray().Select(static strings => strings.LanguageTag)];

        string[] shared =
        [
            .. from first in tags
               from second in tags.Skip(Array.IndexOf(tags, first) + 1)
               from text in Texts
               where Read(first, text) == Read(second, text)
               select $"{first}, {second}: {text.Name}",
        ];

        Assert.Equal(SharedWords, shared);
    }

    /// <summary>
    /// Two texts that changed places are not the same text, so the test above does not see them. A letter
    /// that the language does not have gives them away.
    /// </summary>
    [Theory]
    [InlineData("sk", "ěřů")]
    [InlineData("cs", "äĺľôŕ")]
    [InlineData("de", "áčďéěíĺľňóôŕřšťúůýž")]
    public void NoTranslation_HasALetterThatItsLanguageLacks(string tag, string foreignLetters)
    {
        string[] mixed =
        [
            .. Texts
                .Where(text => foreignLetters.Any(
                    letter => Read(tag, text).Contains(letter, StringComparison.OrdinalIgnoreCase)))
                .Select(static text => text.Name),
        ];

        Assert.Empty(mixed);
    }

    /// <summary>
    /// Slovak and Czech do not leave a one-letter word at the end of a line and do not separate a number
    /// from its noun. The width of the phone decides where a line ends, so these places need a no-break
    /// space.
    /// </summary>
    [Theory]
    [InlineData("sk")]
    [InlineData("cs")]
    public void NoSlovakOrCzechText_LetsALineEndInTheWrongPlace(string tag)
    {
        string[] breakable =
        [
            .. Texts.Where(text => WrongLineEnd().IsMatch(Read(tag, text))).Select(static text => text.Name),
        ];

        Assert.Empty(breakable);
    }

    /// <summary>
    /// A visitor who reads the name of a store expects that store. A hyphen does not make the difference: in
    /// German, an "App-Store" is any store and the "App Store" is the one of Apple.
    /// </summary>
    [Theory]
    [MemberData(nameof(Tags))]
    public void ATextAboutAnUnknownStore_DoesNotReadLikeTheNameOfAKnownOne(string tag)
    {
        foreach (string property in new[] { nameof(PageStrings.ContinueToStore), nameof(PageStrings.ConsentPromptBody) })
        {
            string text = Read(tag, Texts.Single(candidate => candidate.Name == property)).Replace('-', ' ');

            Assert.DoesNotContain("App Store", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Google Play", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string Read(string tag, PropertyInfo text) =>
        (string)text.GetValue(PageLanguage.All.ToArray().Single(strings => strings.LanguageTag == tag))!;

    private static string[] Placeholders(string value) =>
        [.. Placeholder().Matches(value).Select(static match => match.Value)];

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Placeholder();

    /// <summary>An ordinary space after a one-letter word, after a placeholder, or before a number.</summary>
    [GeneratedRegex(@"\b[aikosuvz] |\} | \d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WrongLineEnd();
}
