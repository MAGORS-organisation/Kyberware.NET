using System.Text;

using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Tests.Credentials;

public sealed class KeychainCommandLineTests
{
    [Theory]
    [InlineData("plain", "\"plain\"")]
    [InlineData("", "\"\"")]
    [InlineData("with space", "\"with space\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData("back\\slash", "\"back\\\\slash\"")]
    [InlineData("it's", "\"it's\"")]
    [InlineData("$HOME `id` ; |", "\"$HOME `id` ; |\"")]
    public void Quote_wraps_in_double_quotes_and_escapes_quote_and_backslash(string value, string expected)
    {
        Assert.Equal(expected, KeychainCommandLine.Quote(value));
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("kyberware_AbCd1234_x-y_z")]
    [InlineData("a \"quoted\" \\ mix ' of \\\" everything")]
    [InlineData("\\")]
    [InlineData("\"")]
    [InlineData("'")]
    [InlineData("trailing\\")]
    public void Quoted_values_split_back_to_the_original(string value)
    {
        string line = "cmd " + KeychainCommandLine.Quote(value) + " tail";

        List<string> arguments = SplitLikeSecurity(line);

        Assert.Equal(3, arguments.Count);
        Assert.Equal("cmd", arguments[0]);
        Assert.Equal(value, arguments[1]);
        Assert.Equal("tail", arguments[2]);
    }

    [Theory]
    [InlineData("line\nbreak")]
    [InlineData("carriage\rreturn")]
    public void Quote_refuses_characters_the_line_reader_cannot_carry(string value)
    {
        Assert.Throws<ArgumentException>(() => KeychainCommandLine.Quote(value));
    }

    [Fact]
    public void Quote_refuses_a_NUL_character()
    {
        string value = "nul" + '\0' + "char";

        Assert.Throws<ArgumentException>(() => KeychainCommandLine.Quote(value));
    }

    [Fact]
    public void Add_puts_service_account_and_password_in_quotes()
    {
        string command = KeychainCommandLine.AddGenericPassword("Kyberware", "default", "p\"w");

        Assert.Equal("add-generic-password -U -s \"Kyberware\" -a \"default\" -w \"p\\\"w\"", command);
    }

    [Fact]
    public void Find_prints_the_password_only()
    {
        Assert.Equal(
            "find-generic-password -s \"Kyberware\" -a \"staging\" -w",
            KeychainCommandLine.FindGenericPassword("Kyberware", "staging"));
    }

    [Fact]
    public void Delete_names_service_and_account()
    {
        Assert.Equal(
            "delete-generic-password -s \"Kyberware\" -a \"staging\"",
            KeychainCommandLine.DeleteGenericPassword("Kyberware", "staging"));
    }

    [Fact]
    public void The_longest_credential_fits_one_line_under_the_longest_entry()
    {
        // A token chunk is base64url after its generation prefix, so nothing in it needs escaping.
        string chunk = "0123abcd:" + new string('A', CredentialSecrets.MaxLength - 9);
        string entry = new string('p', 64) + "." + new string('s', 32);

        string line = KeychainCommandLine.AddGenericPassword("Kyberware", entry, chunk);

        Assert.Equal(CredentialSecrets.MaxLength, chunk.Length);
        Assert.True(
            line.Length <= KeychainCommandLine.MaxLineLength,
            "A command line of " + line.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " characters is cut by security -i.");
        Assert.Equal(["add-generic-password", "-U", "-s", "Kyberware", "-a", entry, "-w", chunk], SplitLikeSecurity(line));
    }

    /// <summary>
    /// A model of the argument splitter of <c>security -i</c>: whitespace separates arguments, an
    /// argument that starts with a quote runs to the next quote of the same kind, and a backslash makes
    /// the next character literal inside and outside quotes.
    /// </summary>
    private static List<string> SplitLikeSecurity(string line)
    {
        List<string> arguments = [];
        int i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i]))
            {
                i++;
            }

            if (i >= line.Length)
            {
                break;
            }

            StringBuilder argument = new();
            char quote = line[i] is '"' or '\'' ? line[i++] : '\0';
            while (i < line.Length)
            {
                char c = line[i++];
                if (c == '\\' && i < line.Length)
                {
                    argument.Append(line[i++]);
                }
                else if (quote != '\0' && c == quote)
                {
                    break;
                }
                else if (quote == '\0' && char.IsWhiteSpace(c))
                {
                    break;
                }
                else
                {
                    argument.Append(c);
                }
            }

            arguments.Add(argument.ToString());
        }

        return arguments;
    }
}
