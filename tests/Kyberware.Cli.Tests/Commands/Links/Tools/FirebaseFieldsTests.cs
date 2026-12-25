using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary>The columns of a Firebase Dynamic Links export are found by their names.</summary>
public sealed class FirebaseFieldsTests
{
    [Fact]
    public void Every_documented_name_is_recognized()
    {
        FirebaseField[] fields = Enum.GetValues<FirebaseField>();
        Assert.Equal(FirebaseTestSupport.DocumentedNames, fields.Select(FirebaseFields.Name));

        foreach (FirebaseField field in fields)
        {
            Assert.All(Spellings(FirebaseFields.Name(field)), header =>
            {
                Assert.True(FirebaseFields.TryMatch(header, out FirebaseField found), header);
                Assert.Equal(field, found);
            });
        }
    }

    [Theory]
    [InlineData("Enlace profundo (link)", "Deep link (link)")]
    [InlineData("Titre (st)", "Social title (st)")]
    [InlineData("iTunes connect (at)", "iTunes connect at")]
    [InlineData("(APN)", "Android package name (apn)")]
    public void A_translated_label_is_recognized_by_its_parameter(string header, string expected)
    {
        Assert.True(FirebaseFields.TryMatch(header, out FirebaseField field));
        Assert.Equal(expected, FirebaseFields.Name(field));
    }

    [Theory]
    [InlineData("Enlace profundo")]
    [InlineData("Enlace profundo (enlace)")]
    [InlineData("Deep link (dl)")]
    [InlineData("Clicks")]
    [InlineData("()")]
    [InlineData("?")]
    [InlineData("")]
    public void A_name_that_the_guide_does_not_list_matches_nothing(string header) =>
        Assert.False(FirebaseFields.TryMatch(header, out _));

    [Fact]
    public void A_label_and_a_parameter_of_two_fields_are_refused()
    {
        CliException refused = Assert.Throws<CliException>(() => FirebaseFields.TryMatch("Deep link (apn)", out _));

        Assert.Equal(ExitCodes.Usage, refused.ExitCode);
        Assert.Equal(
            "The column \"Deep link (apn)\" names two fields, Deep link (link) and Android package name (apn).",
            refused.Message);
    }

    /// <summary>The documented name, its label and its parameter, each as a person or a program could write it.</summary>
    private static IEnumerable<string> Spellings(string name)
    {
        int bracket = name.IndexOf(" (", StringComparison.Ordinal);
        string[] parts = bracket < 0 ? [name] : [name, name[..bracket], name[(bracket + 2)..^1]];
        foreach (string part in parts)
        {
            yield return part;
            yield return "  " + part.ToUpperInvariant() + " ";
            yield return part.ToLowerInvariant().Replace("?", string.Empty, StringComparison.Ordinal);
            yield return part.Replace(' ', '_');
        }
    }
}
