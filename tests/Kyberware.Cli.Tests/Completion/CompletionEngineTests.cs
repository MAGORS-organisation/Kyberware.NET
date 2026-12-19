using System.CommandLine.Completions;
using System.Globalization;

using Kyberware.Cli.Completion;

namespace Kyberware.Cli.Tests.Completion;

public sealed class CompletionEngineTests
{
    private static readonly ParserConfiguration Configuration = new() { ResponseFileTokenReplacer = null };

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("kyber")]
    [InlineData("A=1 ")]
    [InlineData("env ")]
    [InlineData("A=1 kyber")]
    [InlineData("env B=2 ")]
    public void Step_1_without_a_complete_program_word_offers_nothing(string line) =>
        Assert.Equal(CompletionAnswer.None, Complete(line));

    [Theory]
    [InlineData("A=1 env B=2 kyberware l")]
    [InlineData("A=\"x y\" kyberware l")]
    [InlineData("  kyberware l")]
    [InlineData("env KYBERWARE_API_KEY=kyb_x kyberware l")]
    [InlineData("./kyberware l")]
    [InlineData("kyberware.exe l")]
    public void Step_1_skips_assignments_and_env_before_the_program_word(string line) =>
        Assert.Equal(["links", "logs", "login"], Values(Complete(line)));

    [Fact]
    public void Step_1_keeps_an_assignment_after_the_program_word_as_an_argument()
    {
        // "x=y" is the value of <link>: the next step offers the options, not the values of <link>.
        CompletionAnswer answer = Complete("kyberware get x=y ");

        Assert.DoesNotContain("autumn", Values(answer));
        Assert.Contains("--help", Values(answer));

        // After a group, "x=y" is a stray argument: the group still offers its subcommands.
        Assert.Equal(["list"], Values(Complete("kyberware links x=y ")));
    }

    [Theory]
    [InlineData("A=", true)]
    [InlineData("_x=1", true)]
    [InlineData("KYBERWARE_API_KEY=kyb_x", true)]
    [InlineData("env", true)]
    [InlineData("1A=2", false)]
    [InlineData("=x", false)]
    [InlineData("Env", false)]
    [InlineData("-e", false)]
    [InlineData("kyberware", false)]
    [InlineData("./kyberware", false)]
    [InlineData("a-b=1", false)]
    public void IsPrefixWord_recognizes_assignments_and_env(string word, bool expected) =>
        Assert.Equal(expected, CompletionEngine.IsPrefixWord(word));

    [Theory]
    [InlineData("kyberware links -- ")]
    [InlineData("kyberware -- l")]
    [InlineData("kyberware links list -- --st")]
    public void Step_2_offers_nothing_after_a_double_dash(string line) =>
        Assert.Equal(CompletionAnswer.None, Complete(line));

    [Fact]
    public void Step_3_puts_the_command_options_first_then_the_recursive_options_of_the_ancestors_nearest_first()
    {
        CompletionAnswer answer = Complete("kyberware links list -");

        Assert.Equal(
            ["--status", "--tag", "--file", "--format", "--flag", "--mode", "--many", "--broken", "--duplicates", "--unsafe", "--scheme",
                "--group-wide", "--help", "--profile", "--json", "--maybe"],
            Values(answer));
    }

    [Fact]
    public void Step_3_offers_a_recursive_option_of_a_grandparent_once_and_never_a_non_recursive_one()
    {
        List<string> values = Values(Complete("kyberware links list --"));

        Assert.Single(values, value => value == "--profile");
        Assert.DoesNotContain("--version", values);
        Assert.DoesNotContain("--links-only", values);
    }

    [Fact]
    public void Step_4_offers_the_values_of_the_option_just_typed()
    {
        CompletionAnswer answer = Complete("kyberware links list --status ");

        Assert.Equal(["active", "archived"], Values(answer));
        Assert.Equal(new string?[] { "Active links", null }, answer.Candidates.Select(candidate => candidate.Description).ToArray());
        Assert.False(answer.Files);
    }

    [Fact]
    public void Step_4_filters_the_values_by_prefix_ignoring_case()
    {
        Assert.Equal(["active"], Values(Complete("kyberware links list --status AC")));
        Assert.Empty(Values(Complete("kyberware links list --status x")));
    }

    [Fact]
    public void Step_4_matches_an_option_token_by_its_alias()
    {
        Assert.Equal(["svg", "png"], Values(Complete("kyberware links list -f ")));
    }

    [Fact]
    public void Step_4_asks_for_file_names_for_a_path_option_without_values()
    {
        CompletionAnswer answer = Complete("kyberware links list -o ");

        Assert.Empty(answer.Candidates);
        Assert.True(answer.Files);
        Assert.True(Complete("kyberware links list --file my").Files);
    }

    [Fact]
    public void Step_4_asks_for_file_names_but_offers_no_value_in_a_quoted_word()
    {
        CompletionAnswer path = Complete("kyberware links list --file \"my");
        CompletionAnswer status = Complete("kyberware links list --status \"ac");

        Assert.Empty(path.Candidates);
        Assert.True(path.Files);
        Assert.Empty(status.Candidates);
        Assert.False(status.Files);
    }

    [Theory]
    [InlineData("kyberware --json ")]
    [InlineData("kyberware --maybe ")]
    public void Step_4_never_offers_values_after_a_boolean_option(string line)
    {
        List<string> values = Values(Complete(line));

        Assert.DoesNotContain("True", values);
        Assert.DoesNotContain("False", values);
        Assert.Equal(["links", "logs", "get", "import", "login"], values);
    }

    [Fact]
    public void Step_4_never_offers_values_after_an_option_with_arity_zero()
    {
        List<string> values = Values(Complete("kyberware links list --flag "));

        Assert.Contains("--status", values);
        Assert.DoesNotContain("--flag", values);
    }

    [Fact]
    public void Step_5_offers_the_option_names_that_start_with_the_word()
    {
        CompletionAnswer answer = Complete("kyberware links list --st");

        Assert.Equal(["--status"], Values(answer));
        Assert.Equal("The status of the links", Assert.Single(answer.Candidates).Description);
        Assert.Equal(["--status"], Values(Complete("kyberware links list --ST")));
    }

    [Theory]
    [InlineData("kyberware links list \"--st")]
    [InlineData("kyberware links list --status=a")]
    [InlineData("kyberware links list --status=")]
    public void Step_5_offers_nothing_for_a_quoted_option_or_one_with_a_value(string line) =>
        Assert.Equal(CompletionAnswer.None, Complete(line));

    [Fact]
    public void Step_5_never_offers_hidden_options_or_aliases()
    {
        List<string> values = Values(Complete("kyberware links list -"));

        Assert.DoesNotContain("--secret", values);
        Assert.DoesNotContain("-o", values);
        Assert.DoesNotContain("-f", values);
        Assert.DoesNotContain("-h", values);
        Assert.DoesNotContain("-?", values);
        Assert.DoesNotContain("/?", values);
    }

    [Fact]
    public void Step_5_offers_a_repeatable_option_again_and_a_single_one_not()
    {
        List<string> values = Values(Complete("kyberware links list --tag a --status active -"));

        Assert.Contains("--tag", values);
        Assert.DoesNotContain("--status", values);
    }

    [Fact]
    public void Step_5_does_not_count_an_implicit_option_result_as_given()
    {
        Assert.Contains("--mode", Values(Complete("kyberware links list -")));
        Assert.DoesNotContain("--mode", Values(Complete("kyberware links list --mode x -")));
    }

    [Fact]
    public void Step_6_offers_the_visible_subcommands_in_tree_order()
    {
        CompletionAnswer answer = Complete("kyberware ");

        Assert.Equal(["links", "logs", "get", "import", "login"], Values(answer));
        Assert.Equal("Manage links", answer.Candidates[0].Description);
        Assert.DoesNotContain("hidden", Values(answer));
    }

    [Fact]
    public void Step_6_filters_the_subcommands_by_prefix_ignoring_case()
    {
        Assert.Equal(["links", "logs", "login"], Values(Complete("kyberware l")));
        Assert.Equal(["links"], Values(Complete("kyberware LI")));
        Assert.Empty(Values(Complete("kyberware x")));
    }

    [Fact]
    public void Step_6_offers_nothing_for_a_quoted_word()
    {
        Assert.Equal(CompletionAnswer.None, Complete("kyberware \"li"));
        Assert.Equal(CompletionAnswer.None, Complete("kyberware links 'l"));
    }

    [Fact]
    public void Step_7_offers_the_values_of_the_next_argument()
    {
        Assert.Equal(["autumn", "winter"], Values(Complete("kyberware get ")));
        Assert.Equal(["winter"], Values(Complete("kyberware get w")));
    }

    [Fact]
    public void Step_7_asks_for_file_names_for_a_path_argument()
    {
        CompletionAnswer answer = Complete("kyberware import ");

        Assert.Empty(answer.Candidates);
        Assert.True(answer.Files);
    }

    [Fact]
    public void Step_7_skips_a_hidden_argument_and_shows_the_options()
    {
        List<string> values = Values(Complete("kyberware login "));

        Assert.Equal(["--with-token", "--help", "--profile", "--json", "--maybe"], values);
        Assert.Equal(CompletionAnswer.None, Complete("kyberware login kyb"));
    }

    [Fact]
    public void Step_8_offers_the_options_when_nothing_positional_is_left()
    {
        List<string> values = Values(Complete("kyberware get autumn "));

        Assert.Equal(["--help", "--profile", "--json", "--maybe"], values);
    }

    [Fact]
    public void Step_8_offers_nothing_for_a_typed_word_when_nothing_positional_is_left()
    {
        Assert.Equal(CompletionAnswer.None, Complete("kyberware get autumn w"));
        Assert.Equal(CompletionAnswer.None, Complete("kyberware get autumn \""));
    }

    [Fact]
    public void A_source_that_throws_contributes_nothing()
    {
        Assert.Equal(["ok"], Values(Complete("kyberware links list --broken ")));
    }

    [Fact]
    public void Duplicate_values_are_offered_once()
    {
        Assert.Equal(["a", "b", "c"], Values(Complete("kyberware links list --duplicates ")));
    }

    [Fact]
    public void At_most_two_hundred_values_are_offered()
    {
        List<string> values = Values(Complete("kyberware links list --many "));

        Assert.Equal(CompletionEngine.MaxCandidates, values.Count);
        Assert.Equal("v000", values[0]);
        Assert.Equal("v199", values[^1]);
    }

    [Fact]
    public void Unsafe_values_are_dropped()
    {
        Assert.Equal(["good", "links:read"], Values(Complete("kyberware links list --unsafe ")));
    }

    [Fact]
    public void Unsafe_option_and_command_names_are_never_offered()
    {
        Assert.DoesNotContain("--Upper", Values(Complete("kyberware links list --")));
        Assert.DoesNotContain("Bad_Name", Values(Complete("kyberware links ")));
    }

    [Fact]
    public void A_scheme_value_keeps_its_colon()
    {
        Assert.Equal(["https://kyberware.example.com"], Values(Complete("kyberware links list --scheme https:")));
    }

    private static CompletionAnswer Complete(string line) => CompletionEngine.Complete(Tree(), line, Configuration);

    private static List<string> Values(CompletionAnswer answer) => answer.Candidates.Select(candidate => candidate.Value).ToList();

    /// <summary>
    /// A small tree shaped like the CLI's: recursive globals on the root, a group with a recursive option of its own, a
    /// leaf with every kind of option, leaves with a value argument, a path argument and a hidden argument, and a hidden
    /// command.
    /// </summary>
    private static RootCommand Tree()
    {
        RootCommand root = new("kyb-test");
        Option<string?> profile = new("--profile") { Description = "The profile to use. Default: the current one.", Recursive = true };
        profile.CompletionSources.Add("default", "staging");
        root.Options.Add(profile);
        root.Options.Add(new Option<bool>("--json") { Description = "Same as --output json.", Recursive = true });
        root.Options.Add(new Option<bool?>("--maybe") { Recursive = true });

        Command links = new("links", "Manage links. More text follows.");
        links.Options.Add(new Option<bool>("--links-only"));
        links.Options.Add(new Option<string?>("--group-wide") { Recursive = true });

        Command list = new("list", "List the links.");
        Option<string?> status = new("--status") { Description = "The status of the links.", Arity = ArgumentArity.ExactlyOne };
        status.CompletionSources.Add(_ => [new CompletionItem("active", detail: "Active links."), new CompletionItem("archived")]);
        Option<string?> format = new("--format", "-f") { Arity = ArgumentArity.ExactlyOne };
        format.CompletionSources.Add("svg", "png");
        Option<string?> scheme = new("--scheme") { Arity = ArgumentArity.ExactlyOne };
        scheme.CompletionSources.Add("https://kyberware.example.com");

        list.Options.Add(status);
        list.Options.Add(new Option<string[]>("--tag") { Arity = ArgumentArity.OneOrMore, AllowMultipleArgumentsPerToken = false });
        list.Options.Add(new Option<string?>("--file", "-o") { HelpName = "path|-", Arity = ArgumentArity.ExactlyOne });
        list.Options.Add(format);
        list.Options.Add(new Option<string?>("--flag") { Arity = ArgumentArity.Zero });
        list.Options.Add(new Option<string>("--mode") { DefaultValueFactory = _ => "fast" });
        list.Options.Add(WithSource("--many", _ => Enumerable.Range(0, 250).Select(i => "v" + i.ToString("D3", CultureInfo.InvariantCulture))));
        list.Options.Add(WithSources("--broken", [_ => throw new InvalidOperationException("broken"), _ => Throwing(), _ => ["ok"]]));
        list.Options.Add(WithSources("--duplicates", [_ => ["a", "b"], _ => ["b", "c", "a"]]));
        list.Options.Add(WithSource("--unsafe", _ => ["good", "bad value", "-dash", ":files", "x;y", "links:read", "caf\u00e9"]));
        list.Options.Add(scheme);
        list.Options.Add(new Option<string?>("--secret") { Hidden = true });
        list.Options.Add(new Option<string?>("--Upper"));
        links.Subcommands.Add(list);
        links.Subcommands.Add(new Command("Bad_Name"));
        root.Subcommands.Add(links);

        root.Subcommands.Add(new Command("logs", "Show the logs."));

        Command get = new("get", "Show one link.");
        Argument<string?> link = new("link") { Arity = ArgumentArity.ExactlyOne };
        link.CompletionSources.Add("autumn", "winter");
        get.Arguments.Add(link);
        root.Subcommands.Add(get);

        Command import = new("import", "Import links.");
        import.Arguments.Add(new Argument<string>("file"));
        root.Subcommands.Add(import);

        Command login = new("login", "Sign in.");
        login.Options.Add(new Option<bool>("--with-token") { Arity = ArgumentArity.Zero });
        login.Arguments.Add(new Argument<string[]>("value") { Hidden = true, Arity = ArgumentArity.ZeroOrMore });
        root.Subcommands.Add(login);

        root.Subcommands.Add(new Command("hidden") { Hidden = true });
        return root;
    }

    private static Option<string?> WithSource(string name, Func<CompletionContext, IEnumerable<string>> source) =>
        WithSources(name, [source]);

    private static Option<string?> WithSources(string name, Func<CompletionContext, IEnumerable<string>>[] sources)
    {
        Option<string?> option = new(name) { Arity = ArgumentArity.ExactlyOne };
        foreach (Func<CompletionContext, IEnumerable<string>> source in sources)
        {
            option.CompletionSources.Add(source);
        }

        return option;
    }

    private static IEnumerable<string> Throwing()
    {
        yield return "partial";
        throw new InvalidOperationException("broken while enumerating");
    }
}
