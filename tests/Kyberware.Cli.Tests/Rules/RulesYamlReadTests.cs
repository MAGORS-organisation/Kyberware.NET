using System.Diagnostics;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RulesYamlReadTests
{
    [Fact]
    public void Block_style_document_reads_into_the_server_records()
    {
        IReadOnlyList<RoutingRule> rules = RuleSamples.ReadValid(RuleSamples.AutumnYaml);

        Assert.True(RuleEquality.Same(RuleSamples.Autumn(), rules));
        Assert.Equal(RoutingActionKind.AppOrStore, rules[0].Then.Action);
        Assert.Equal(["SK", "CZ"], rules[1].When!.Country!);
        Assert.Null(rules[2].When);
        Assert.Equal(InterstitialMode.Auto, rules[2].Then.Interstitial);
    }

    [Fact]
    public void Flow_style_document_reads_the_same()
    {
        const string yaml = """
            rules: [
              {id: ios, when: {platform: [ios]}, then: {action: app_or_store, deeplink_path: /campaign/autumn, store_url: "https://apps.apple.com/app/id123456789"}},
              {id: android-sk-cz, when: {platform: [android], country: [SK, CZ]}, then: {action: app_or_store, store_url: "https://play.google.com/store/apps/details?id=com.example.shop"}},
              {id: default, then: {action: web, url: "https://shop.example.com/autumn"}}
            ]
            """;

        Assert.True(RuleEquality.Same(RuleSamples.Autumn(), RuleSamples.ReadValid(yaml)));
    }

    [Fact]
    public void Json_document_reads_the_same()
    {
        const string json = """
            {"rules": [
              {"id": "ios", "when": {"platform": ["ios"]}, "then": {"action": "app_or_store", "deeplink_path": "/campaign/autumn", "store_url": "https://apps.apple.com/app/id123456789"}},
              {"id": "android-sk-cz", "when": {"platform": ["android"], "country": ["SK", "CZ"]}, "then": {"action": "app_or_store", "store_url": "https://play.google.com/store/apps/details?id=com.example.shop"}},
              {"id": "default", "then": {"action": "web", "url": "https://shop.example.com/autumn", "interstitial": "auto"}}
            ]}
            """;

        Assert.True(RuleEquality.Same(RuleSamples.Autumn(), RuleSamples.ReadValid(json)));
    }

    [Fact]
    public void Bare_list_such_as_routing_rules_from_links_get_reads_the_same()
    {
        const string json = """
            [{"id": "default", "when": null, "then": {"action": "web", "url": "https://shop.example.com/autumn"}}]
            """;

        IReadOnlyList<RoutingRule> rules = RuleSamples.ReadValid(json);

        Assert.True(RuleEquality.Same([RuleSamples.Default()], rules));
    }

    [Theory]
    [InlineData("rules:\n")]
    [InlineData("rules: ~\n")]
    [InlineData("rules: []\n")]
    [InlineData("[]")]
    public void Empty_rules_list_reads_as_no_rules_and_is_not_an_empty_document(string yaml)
    {
        RulesParseResult result = RulesYaml.Read(yaml);

        Assert.Empty(result.Problems);
        Assert.NotNull(result.Rules);
        Assert.Empty(result.Rules);
        Assert.False(result.IsEmpty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n")]
    [InlineData("# Routing rules of go.example.com/autumn\n# nothing else\n")]
    [InlineData("~\n")]
    [InlineData("null")]
    [InlineData("---\n")]
    [InlineData("\xFEFF")]
    public void Text_without_content_is_empty(string yaml)
    {
        RulesParseResult result = RulesYaml.Read(yaml);

        Assert.True(result.IsEmpty);
        Assert.Empty(result.Problems);
        Assert.NotNull(result.Rules);
        Assert.Empty(result.Rules);
    }

    [Fact]
    public void Leading_byte_order_mark_is_ignored()
    {
        IReadOnlyList<RoutingRule> rules = RuleSamples.ReadValid("\xFEFF" + RuleSamples.AutumnYaml);

        Assert.Equal(3, rules.Count);
    }

    [Fact]
    public void Single_value_is_read_as_a_one_item_list()
    {
        const string yaml = """
            rules:
              - id: sk
                when:
                  platform: android
                  country: SK
                  region: Bratislava Region
                  language: sk
                  channel: in_app_ig
                  time_window:
                    hours_utc: 9
                then: {action: web, url: "https://example.com/sk"}
              - id: default
                then: {action: web, url: "https://example.com"}
            """;

        RuleCondition when = RuleSamples.ReadValid(yaml)[0].When!;

        Assert.Equal(["android"], when.Platform!);
        Assert.Equal(["SK"], when.Country!);
        Assert.Equal(["Bratislava Region"], when.Region!);
        Assert.Equal(["sk"], when.Language!);
        Assert.Equal(["in_app_ig"], when.Channel!);
        Assert.Equal([9], when.TimeWindow!.HoursUtc!);
    }

    [Fact]
    public void Plain_scalars_in_string_fields_stay_the_literal_text()
    {
        const string yaml = """
            rules:
              - id: 18
                when:
                  country: [NO]
                  region: [true, yes, off, 1e3, 0x1F, 2026-12-24]
                  os_version: {eq: 18}
                  app_version: {gte: 1.10, lt: 2.0}
                then: {action: web, url: "https://example.com/no"}
              - id: NO
                then: {action: web, url: "https://example.com"}
            """;

        IReadOnlyList<RoutingRule> rules = RuleSamples.ReadValid(yaml);

        Assert.Equal("18", rules[0].Id);
        Assert.Equal("NO", rules[1].Id);
        Assert.Equal(["NO"], rules[0].When!.Country!);
        Assert.Equal(["true", "yes", "off", "1e3", "0x1F", "2026-12-24"], rules[0].When!.Region!);
        Assert.Equal("18", rules[0].When!.OsVersion!.Eq);
        Assert.Equal("1.10", rules[0].When!.AppVersion!.Gte);
        Assert.Equal("2.0", rules[0].When!.AppVersion!.Lt);
    }

    [Theory]
    [InlineData("~")]
    [InlineData("null")]
    [InlineData("Null")]
    [InlineData("NULL")]
    [InlineData("")]
    [InlineData("!!null")]
    public void Plain_null_scalars_are_null(string value)
    {
        string yaml = "rules:\n  - id: default\n    when: " + value + "\n    then: {action: web, url: \"https://example.com\"}\n";

        Assert.Null(RuleSamples.ReadValid(yaml)[0].When);
    }

    [Fact]
    public void Quoted_and_tagged_null_words_stay_strings()
    {
        const string yaml = """
            rules:
              - id: first
                when:
                  region:
                    - "null"
                    - '~'
                    - !!str null
                    - |-
                      NULL
                then: {action: web, url: "https://example.com/a"}
              - id: default
                then: {action: web, url: "https://example.com"}
            """;

        Assert.Equal(["null", "~", "null", "NULL"], RuleSamples.ReadValid(yaml)[0].When!.Region!);
    }

    [Fact]
    public void Whole_numbers_may_be_plain_or_quoted()
    {
        const string yaml = """
            rules:
              - id: split
                when:
                  ab:
                    - variant: B
                      percent: 30
                    - variant: C
                      percent: "20"
                  time_window:
                    hours_utc: [9, "10", +11]
                    days_of_week_utc: ['1', 5]
                then: {action: web, url: "https://example.com/b"}
              - id: default
                then: {action: web, url: "https://example.com"}
            """;

        RuleCondition when = RuleSamples.ReadValid(yaml)[0].When!;

        Assert.Equal(30, when.Ab![0].Percent);
        Assert.Equal(20, when.Ab[1].Percent);
        Assert.Equal("C", when.Ab[1].Variant);
        Assert.Equal([9, 10, 11], when.TimeWindow!.HoursUtc!);
        Assert.Equal([1, 5], when.TimeWindow.DaysOfWeekUtc!);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("nine")]
    [InlineData("99999999999")]
    [InlineData("\"9 \"")]
    [InlineData("~")]
    [InlineData("[9]")]
    public void Not_a_whole_number_is_a_shape_problem(string value)
    {
        string yaml = "rules:\n  - id: a\n    when:\n      ab:\n        - variant: B\n          percent: " + value
            + "\n    then: {action: web, url: \"https://example.com/a\"}\n  - id: default\n    then: {action: web, url: \"https://example.com\"}\n";

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(new RuleProblem("rules[0].when.ab[0].percent", "Expected a whole number.", 6, 20, RuleProblemSource.Shape), problem);
    }

    [Theory]
    [InlineData("App-Or-Store", RoutingActionKind.AppOrStore)]
    [InlineData("STORE_ONLY", RoutingActionKind.StoreOnly)]
    [InlineData(" app-only ", RoutingActionKind.AppOnly)]
    [InlineData("Block", RoutingActionKind.Block)]
    [InlineData("web", RoutingActionKind.Web)]
    public void Actions_are_read_ignoring_case_with_dashes_for_underscores(string value, RoutingActionKind expected)
    {
        string yaml = "rules:\n  - id: default\n    then:\n      action: \"" + value + "\"\n      url: https://example.com\n"
            + "      store_url: https://apps.apple.com/app/id1\n";

        Assert.Equal(expected, RuleSamples.ReadValid(yaml)[0].Then.Action);
    }

    [Theory]
    [InlineData("ALWAYS", InterstitialMode.Always)]
    [InlineData("never", InterstitialMode.Never)]
    [InlineData("Auto", InterstitialMode.Auto)]
    [InlineData("~", InterstitialMode.Auto)]
    public void Interstitial_modes_are_read_ignoring_case(string value, InterstitialMode expected)
    {
        string yaml = "rules:\n  - id: default\n    then:\n      action: web\n      url: https://example.com\n      interstitial: " + value + "\n";

        Assert.Equal(expected, RuleSamples.ReadValid(yaml)[0].Then.Interstitial);
    }

    [Fact]
    public void Time_window_takes_offsets_and_reads_a_date_alone_as_midnight_utc()
    {
        const string yaml = """
            rules:
              - id: launch
                when:
                  time_window:
                    from: 2026-12-24
                    to: 2026-12-26T18:30:00+01:00
                then: {action: web, url: "https://example.com/launch"}
              - id: default
                then: {action: web, url: "https://example.com"}
            """;

        TimeWindowPredicate window = RuleSamples.ReadValid(yaml)[0].When!.TimeWindow!;

        Assert.Equal(new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero), window.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 18, 30, 0, TimeSpan.FromHours(1)), window.To);
        Assert.Equal(TimeSpan.FromHours(1), window.To!.Value.Offset);
    }

    [Theory]
    [InlineData("2026-12-24T18:00")]
    [InlineData("2026-12-24T18:00:00")]
    [InlineData("tomorrow")]
    [InlineData("2026-13-01")]
    public void Time_without_offset_is_a_shape_problem(string value)
    {
        string yaml = "rules:\n  - id: a\n    when:\n      time_window:\n        from: " + value
            + "\n    then: {action: web, url: \"https://example.com/a\"}\n  - id: default\n    then: {action: web, url: \"https://example.com\"}\n";

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(
            new RuleProblem(
                "rules[0].when.time_window.from",
                "Write the time with its UTC offset, for example 2026-12-24T18:00:00Z. A date alone means 00:00 UTC.",
                5,
                15,
                RuleProblemSource.Shape),
            problem);
    }

    [Fact]
    public void Problems_leave_the_rules_unread()
    {
        RulesParseResult result = RulesYaml.Read("rules:\n  - id: a\n    colour: red\n    then: {action: web, url: \"https://example.com\"}\n");

        Assert.Null(result.Rules);
        Assert.False(result.IsEmpty);
        Assert.Single(result.Problems);
    }

    [Theory]
    [InlineData("rules: [a, b\n", "While parsing a flow sequence, did not find expected ',' or ']'.", 2, 1)]
    [InlineData("rules:\n  - id: a\n   then: b\n", "While parsing a block collection, did not find expected '-' indicator.", 3, 4)]
    [InlineData("rules: \"open\n", "While scanning a quoted scalar, found unexpected end of stream.", 1, 8)]
    public void Invalid_yaml_is_a_syntax_problem_at_the_parser_position(string yaml, string message, int line, int column)
    {
        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(new RuleProblem("rules", message, line, column, RuleProblemSource.Syntax), problem);
    }

    [Fact]
    public void Malformed_escape_that_the_parser_does_not_report_is_still_a_syntax_problem()
    {
        RuleProblem problem = Assert.Single(RulesYaml.Read("rules: [\"\\uDC00\\uD800\"]\n").Problems);

        Assert.Equal(new RuleProblem("rules", "The file is not valid YAML.", null, null, RuleProblemSource.Syntax), problem);
    }

    [Fact]
    public void Anchors_and_aliases_are_refused()
    {
        const string yaml = """
            rules:
              - id: a
                when: &sk
                  country: [SK]
                then: {action: web, url: "https://example.com/a"}
              - id: b
                when: *sk
                then: {action: web, url: "https://example.com/b"}
            """;

        IReadOnlyList<RuleProblem> problems = RulesYaml.Read(yaml).Problems;

        Assert.Equal(
            [
                new RuleProblem("rules", "Anchors and aliases (& and *) are not supported.", 3, 11, RuleProblemSource.Syntax),
                new RuleProblem("rules", "Anchors and aliases (& and *) are not supported.", 7, 11, RuleProblemSource.Syntax),
            ],
            problems);
    }

    [Theory]
    [InlineData("!custom", "Tags such as !custom are not supported.")]
    [InlineData("!!binary", "Tags such as !!binary are not supported.")]
    [InlineData("!", "Tags such as ! are not supported.")]
    public void Tags_outside_the_core_schema_are_refused(string tag, string message)
    {
        string yaml = "rules:\n  - id: " + tag + " a\n    then: {action: web, url: \"https://example.com\"}\n";

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(new RuleProblem("rules", message, 2, 9, RuleProblemSource.Syntax), problem);
    }

    [Fact]
    public void Core_tags_are_accepted()
    {
        const string yaml = """
            rules: !!seq
              - !!map
                id: !!str default
                then: {action: web, url: "https://example.com"}
            """;

        Assert.Equal("default", Assert.Single(RuleSamples.ReadValid(yaml)).Id);
    }

    [Fact]
    public void Second_document_is_refused()
    {
        string yaml = RuleSamples.AutumnYaml + "\n---\nrules: []\n";

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(new RuleProblem("rules", "The file holds more than one YAML document.", 24, 1, RuleProblemSource.Syntax), problem);
    }

    [Fact]
    public void Duplicate_key_is_refused_at_the_second_key()
    {
        const string yaml = """
            rules:
              - id: a
                then: {action: web, url: "https://example.com"}
                id: b
            """;

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(new RuleProblem("rules", "The key \"id\" appears twice.", 4, 5, RuleProblemSource.Syntax), problem);
    }

    [Fact]
    public void List_as_a_key_is_refused()
    {
        RuleProblem problem = Assert.Single(RulesYaml.Read("? [a, b]\n: c\n").Problems);

        Assert.Equal(new RuleProblem("rules", "Keys must be plain names.", 1, 3, RuleProblemSource.Syntax), problem);
    }

    [Fact]
    public void Nesting_deeper_than_32_levels_is_refused()
    {
        string yaml = "rules: " + new string('[', 32) + new string(']', 32) + "\n";

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(new RuleProblem("rules", "The document is nested too deeply.", 1, 39, RuleProblemSource.Syntax), problem);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Deep_nesting_is_refused_at_the_first_level_too_many_without_reading_the_rest(bool closed)
    {
        const int Levels = 200_000;
        string yaml = "rules: " + new string('[', Levels) + (closed ? new string(']', Levels) : string.Empty) + "\n";
        long started = Stopwatch.GetTimestamp();

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        // Read to its end, this nesting takes YamlDotNet minutes; refused at level 33, a moment.
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10), "Reading a deeply nested document took too long.");
        Assert.Equal(new RuleProblem("rules", "The document is nested too deeply.", 1, 39, RuleProblemSource.Syntax), problem);
    }

    [Fact]
    public void An_earlier_problem_is_still_reported_before_too_deep_nesting()
    {
        string yaml = "rules: !custom\n  - " + new string('[', 40) + "\n";

        IReadOnlyList<RuleProblem> problems = RulesYaml.Read(yaml).Problems;

        RuleProblem[] expected =
        [
            new("rules", "Tags such as !custom are not supported.", 1, 8, RuleProblemSource.Syntax),
            new("rules", "The document is nested too deeply.", 2, 35, RuleProblemSource.Syntax),
        ];
        Assert.Equal(expected, problems);
    }

    [Fact]
    public void Nesting_of_32_levels_reaches_the_shape_check()
    {
        string yaml = "rules: " + new string('[', 31) + new string(']', 31) + "\n";

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(RuleProblemSource.Shape, problem.Source);
    }

    [Fact]
    public void Document_over_one_mebibyte_is_refused()
    {
        string yaml = "rules: []\n#" + new string('x', RulesYaml.MaxDocumentBytes) + "\n";

        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(new RuleProblem("rules", "The file is larger than 1 MiB.", null, null, RuleProblemSource.Syntax), problem);
    }

    [Fact]
    public void Size_limit_counts_utf8_bytes()
    {
        string comment = "# " + new string('ž', (RulesYaml.MaxDocumentBytes / 2) - 10) + "\n";

        Assert.Empty(RulesYaml.Read(comment + "rules: []\n").Problems);
        Assert.Single(RulesYaml.Read(comment + "# " + new string('ž', 20) + "\nrules: []\n").Problems);
    }

    [Theory]
    [InlineData("colour: red\nrules: []\n", "rules", "Unknown field \"colour\". Allowed here: rules.", 1, 1)]
    [InlineData("rule: []\n", "rules", "Unknown field \"rule\". Allowed here: rules.", 1, 1)]
    [InlineData("just text\n", "rules", "The file must hold a \"rules:\" list.", 1, 1)]
    [InlineData("{}\n", "rules", "The file must hold a \"rules:\" list.", 1, 1)]
    [InlineData("rules: text\n", "rules", "Expected a list.", 1, 8)]
    [InlineData("rules: {id: a}\n", "rules", "Expected a list.", 1, 8)]
    [InlineData("rules:\n  - just text\n", "rules[0]", "Expected a mapping.", 2, 5)]
    [InlineData("rules:\n  - id: a\n    colour: red\n    then: {action: web}\n", "rules[0].colour", "Unknown field \"colour\". Allowed here: id, when, then.", 3, 5)]
    [InlineData("rules:\n  - then: {action: web}\n", "rules[0]", "The field \"id\" is missing.", 2, 5)]
    [InlineData("rules:\n  - id: a\n", "rules[0]", "The field \"then\" is missing.", 2, 5)]
    [InlineData("rules:\n  - id: [a]\n    then: {action: web}\n", "rules[0].id", "Expected a single value, not a list or mapping.", 2, 9)]
    [InlineData("rules:\n  - id: a\n    when: [ios]\n    then: {action: web}\n", "rules[0].when", "Expected a mapping.", 3, 11)]
    [InlineData("rules:\n  - id: a\n    when: {os: ios}\n    then: {action: web}\n", "rules[0].when.os", "Unknown field \"os\". Allowed here: platform, country, region, language, channel, os_version, app_version, time_window, ab.", 3, 12)]
    [InlineData("rules:\n  - id: a\n    when: {country: {sk: 1}}\n    then: {action: web}\n", "rules[0].when.country", "Expected a list.", 3, 21)]
    [InlineData("rules:\n  - id: a\n    when: {country: [[SK]]}\n    then: {action: web}\n", "rules[0].when.country[0]", "Expected a single value, not a list or mapping.", 3, 22)]
    [InlineData("rules:\n  - id: a\n    when: {os_version: 17}\n    then: {action: web}\n", "rules[0].when.os_version", "Expected a mapping.", 3, 24)]
    [InlineData("rules:\n  - id: a\n    when: {os_version: {min: 17}}\n    then: {action: web}\n", "rules[0].when.os_version.min", "Unknown field \"min\". Allowed here: eq, gt, gte, lt, lte.", 3, 25)]
    [InlineData("rules:\n  - id: a\n    when: {time_window: {start: 1}}\n    then: {action: web}\n", "rules[0].when.time_window.start", "Unknown field \"start\". Allowed here: from, to, hours_utc, days_of_week_utc.", 3, 26)]
    [InlineData("rules:\n  - id: a\n    when: {time_window: {hours_utc: {a: 1}}}\n    then: {action: web}\n", "rules[0].when.time_window.hours_utc", "Expected a list.", 3, 37)]
    [InlineData("rules:\n  - id: a\n    when: {ab: {variant: B}}\n    then: {action: web}\n", "rules[0].when.ab", "Expected a list.", 3, 16)]
    [InlineData("rules:\n  - id: a\n    when: {ab: [B]}\n    then: {action: web}\n", "rules[0].when.ab[0]", "Expected a mapping.", 3, 17)]
    [InlineData("rules:\n  - id: a\n    when: {ab: [{variant: B, share: 3, percent: 1}]}\n    then: {action: web}\n", "rules[0].when.ab[0].share", "Unknown field \"share\". Allowed here: variant, percent.", 3, 30)]
    [InlineData("rules:\n  - id: a\n    when: {ab: [{percent: 30}]}\n    then: {action: web}\n", "rules[0].when.ab[0]", "The field \"variant\" is missing.", 3, 17)]
    [InlineData("rules:\n  - id: a\n    when: {ab: [{variant: B}]}\n    then: {action: web}\n", "rules[0].when.ab[0]", "The field \"percent\" is missing.", 3, 17)]
    [InlineData("rules:\n  - id: a\n    then: web\n", "rules[0].then", "Expected a mapping.", 3, 11)]
    [InlineData("rules:\n  - id: a\n    then:\n", "rules[0].then", "Expected a mapping.", 3, 10)]
    [InlineData("rules:\n  - id: a\n    then: {url: \"https://example.com\"}\n", "rules[0].then", "The field \"action\" is missing.", 3, 11)]
    [InlineData("rules:\n  - id: a\n    then: {action: ~}\n", "rules[0].then.action", "The field \"action\" is missing.", 3, 20)]
    [InlineData("rules:\n  - id: a\n    then: {action: redirect}\n", "rules[0].then.action", "Unknown action \"redirect\". Allowed: web, app_or_store, store_only, app_only, block.", 3, 20)]
    [InlineData("rules:\n  - id: a\n    then: {action: [web]}\n", "rules[0].then.action", "Expected a single value, not a list or mapping.", 3, 20)]
    [InlineData("rules:\n  - id: a\n    then: {action: web, interstitial: sometimes}\n", "rules[0].then.interstitial", "Unknown interstitial mode \"sometimes\". Allowed: auto, always, never.", 3, 39)]
    [InlineData("rules:\n  - id: a\n    then: {action: web, target: x}\n", "rules[0].then.target", "Unknown field \"target\". Allowed here: action, url, store_url, deeplink_path, referrer_template, interstitial.", 3, 25)]
    [InlineData("rules:\n  - id: a\n    then: {action: web, url: {a: b}}\n", "rules[0].then.url", "Expected a single value, not a list or mapping.", 3, 30)]
    public void Shape_problems_are_reported_with_path_message_and_position(
        string yaml, string path, string message, int line, int column)
    {
        RuleProblem problem = Assert.Single(RulesYaml.Read(yaml).Problems);

        Assert.Equal(new RuleProblem(path, message, line, column, RuleProblemSource.Shape), problem);
    }

    [Fact]
    public void Every_shape_problem_of_a_document_is_reported()
    {
        const string yaml = """
            rules:
              - id: a
                colour: red
                then: {action: redirect}
              - when: {country: [SK]}
                size: 3
            """;

        IReadOnlyList<RuleProblem> problems = RulesYaml.Read(yaml).Problems;

        Assert.Equal(
            ["rules[0].colour", "rules[0].then.action", "rules[1]", "rules[1]", "rules[1].size"],
            problems.Select(problem => problem.Path));
        Assert.Equal([3, 4, 5, 5, 6], problems.Select(problem => problem.Line ?? 0));
    }

    [Fact]
    public void Source_map_records_every_kind_of_path()
    {
        const string yaml = """
            # header
            rules:
              - id: ios
                when:
                  platform: [ios]
                  os_version: {gte: "17"}
                then:
                  action: app_or_store
                  store_url: https://apps.apple.com/app/id1
              - id: android-sk-cz
                when:
                  country:
                    - SK
                    - CZ
                  ab:
                    - {variant: B, percent: 50}
                  time_window:
                    hours_utc: [9]
                then: {action: web, url: "https://example.com/android"}
              - id: default
                then: {action: web, url: "https://example.com"}
            """;

        RulesSourceMap map = RulesYaml.Read(yaml).SourceMap;

        Assert.Equal((2, 1), map.Find("rules"));
        Assert.Equal((3, 5), map.Find("rules[0]"));
        Assert.Equal((3, 5), map.Find("rules[0].id"));
        Assert.Equal((5, 7), map.Find("rules[0].when.platform"));
        Assert.Equal((5, 18), map.Find("rules[0].when.platform[0]"));
        Assert.Equal((6, 20), map.Find("rules[0].when.os_version.gte"));
        Assert.Equal((9, 7), map.Find("rules[0].then.store_url"));
        Assert.Equal((10, 5), map.Find("rules[1]"));
        Assert.Equal((14, 11), map.Find("rules[1].when.country[1]"));
        Assert.Equal((16, 11), map.Find("rules[1].when.ab[0]"));
        Assert.Equal((16, 24), map.Find("rules[1].when.ab[0].percent"));
        Assert.Equal((18, 21), map.Find("rules[1].when.time_window.hours_utc[0]"));
        Assert.Equal((19, 25), map.Find("rules[1].then.url"));
        Assert.Equal((21, 5), map.Find("rules[2].then"));
    }

    [Fact]
    public void Source_map_falls_back_to_the_nearest_recorded_ancestor()
    {
        RulesSourceMap map = RulesYaml.Read(RuleSamples.AutumnYaml).SourceMap;

        Assert.Equal(map.Find("rules[1].when.country"), map.Find("rules[1].when.country[7]"));
        Assert.Equal(map.Find("rules[2].then.url"), map.Find("rules[2].then.url.host"));
        Assert.Equal(map.Find("rules[0].when"), map.Find("rules[0].when.ab[0].percent"));
        Assert.Equal(map.Find("rules[0]"), map.Find("rules[0].colour"));
        Assert.Equal(map.Find("rules"), map.Find("rules[9].then"));
        Assert.Null(map.Find("target_url"));
        Assert.Null(RulesSourceMap.Empty.Find("rules[0]"));
    }

    [Fact]
    public void Bare_list_maps_rules_to_the_root()
    {
        RulesSourceMap map = RulesYaml.Read("\n- id: default\n  then: {action: web, url: \"https://example.com\"}\n").SourceMap;

        Assert.Equal((2, 1), map.Find("rules"));
        Assert.Equal((2, 3), map.Find("rules[0]"));
    }
}
