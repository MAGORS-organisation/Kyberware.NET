using System.Globalization;
using System.Text.Json;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;
using Xunit;

namespace Kyberware.UnitTests.Routing;

/// <summary>
/// Validation runs at write time, so an invalid rule set never reaches the hot
/// path. The error Path strings are part of the API contract (RFC 9457 problem details point the
/// admin UI at one field), so they are asserted, not just the number of errors.
/// </summary>
public sealed class RoutingRuleValidatorTests
{
    private static readonly RuleAction WebAction = new()
    {
        Action = RoutingActionKind.Web,
        Url = "https://example.com/",
    };

    // ---------------------------------------------------------------- the default rule

    [Fact]
    public void Validate_RuleSetWithoutADefaultRule_IsInvalid()
    {
        List<RoutingRule> rules =
        [
            Rule("ios", new RuleCondition { Platform = ["ios"] }),
            Rule("android", new RuleCondition { Platform = ["android"] }),
        ];

        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(rules);

        Assert.False(RoutingRuleValidator.IsValid(rules));
        RoutingValidationError error = Assert.Single(errors);
        Assert.Equal("rules", error.Path);
        Assert.Contains("default rule", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_NullOrEmptyRuleSet_IsInvalid()
    {
        Assert.Equal("rules", Assert.Single(RoutingRuleValidator.Validate(null)).Path);
        Assert.Equal("rules", Assert.Single(RoutingRuleValidator.Validate([])).Path);
        Assert.False(RoutingRuleValidator.IsValid(null));
        Assert.False(RoutingRuleValidator.IsValid([]));
    }

    [Fact]
    public void Validate_MoreThanOneDefaultRule_IsInvalid()
    {
        List<RoutingRule> rules = [Rule("first", null), Rule("second", null)];

        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(rules);

        Assert.Contains(errors, e => e.Path == "rules" && e.Message.Contains("Exactly one default rule", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_DefaultRuleThatIsNotLast_IsInvalid()
    {
        List<RoutingRule> rules =
        [
            Rule("catch-all", null),
            Rule("ios", new RuleCondition { Platform = ["ios"] }),
        ];

        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(rules);

        RoutingValidationError error = Assert.Single(errors);
        Assert.Equal("rules[0]", error.Path);
        Assert.Contains("must be the last rule", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_MinimalValidRuleSet_HasNoErrors()
    {
        List<RoutingRule> rules = [Rule("default", null)];

        Assert.Empty(RoutingRuleValidator.Validate(rules));
        Assert.True(RoutingRuleValidator.IsValid(rules));
    }

    [Fact]
    public void Validate_RealisticRuleSet_HasNoErrors()
    {
        List<RoutingRule> rules =
        [
            new RoutingRule
            {
                Id = "ios-app",
                When = new RuleCondition
                {
                    Platform = ["ios"],
                    OsVersion = new VersionPredicate { Gte = "16" },
                    Country = ["SK", "CZ"],
                    TimeWindow = new TimeWindowPredicate { HoursUtc = [8, 9, 10], DaysOfWeekUtc = [1, 2, 3, 4, 5] },
                    Ab = [new AbVariant { Variant = "a", Percent = 50 }, new AbVariant { Variant = "b", Percent = 50 }],
                },
                Then = new RuleAction
                {
                    Action = RoutingActionKind.AppOrStore,
                    StoreUrl = "https://apps.apple.com/sk/app/id123456789",
                    DeeplinkPath = "/product/123",
                    Interstitial = InterstitialMode.Auto,
                },
            },
            Rule("default", null),
        ];

        Assert.Empty(RoutingRuleValidator.Validate(rules));
    }

    // ---------------------------------------------------------------- identifiers

    [Fact]
    public void Validate_DuplicateRuleIds_AreReportedOnTheSecondOccurrence()
    {
        List<RoutingRule> rules =
        [
            Rule("promo", new RuleCondition { Platform = ["ios"] }),
            Rule("promo", new RuleCondition { Platform = ["android"] }),
            Rule("default", null),
        ];

        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(rules);

        RoutingValidationError error = Assert.Single(errors);
        Assert.Equal("rules[1].id", error.Path);
        Assert.Contains("Duplicate rule id", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_DuplicateIdsAreCaseSensitive()
    {
        List<RoutingRule> rules =
        [
            Rule("promo", new RuleCondition { Platform = ["ios"] }),
            Rule("PROMO", new RuleCondition { Platform = ["android"] }),
            Rule("default", null),
        ];

        Assert.Empty(RoutingRuleValidator.Validate(rules));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_BlankRuleId_IsInvalid(string id)
    {
        List<RoutingRule> rules = [Rule(id, new RuleCondition { Platform = ["ios"] }), Rule("default", null)];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].id", error.Path);

        // No click event stores the id, so the message must not promise a report by rule.
        Assert.DoesNotContain("click", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("report", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_NullRule_IsReportedAtItsIndex()
    {
        List<RoutingRule> rules = [null!, Rule("default", null)];

        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(rules);

        Assert.Contains(errors, e => e.Path == "rules[0]" && e.Message.Contains("null", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- actions and URLs

    [Fact]
    public void Validate_WebActionWithoutAUrl_IsInvalid()
    {
        List<RoutingRule> rules = [new RoutingRule { Id = "default", When = null, Then = new RuleAction { Action = RoutingActionKind.Web } }];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].then.url", error.Path);
    }

    [Theory]
    [InlineData(RoutingActionKind.AppOrStore)]
    [InlineData(RoutingActionKind.StoreOnly)]
    public void Validate_StoreActionWithoutAStoreUrl_IsInvalid(RoutingActionKind action)
    {
        List<RoutingRule> rules = [new RoutingRule { Id = "default", When = null, Then = new RuleAction { Action = action } }];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].then.store_url", error.Path);
    }

    [Theory]
    [InlineData(RoutingActionKind.AppOnly)]
    [InlineData(RoutingActionKind.Block)]
    public void Validate_ActionThatNeedsNoUrl_IsValidWithoutOne(RoutingActionKind action)
    {
        List<RoutingRule> rules = [new RoutingRule { Id = "default", When = null, Then = new RuleAction { Action = action } }];

        Assert.Empty(RoutingRuleValidator.Validate(rules));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<h1>x</h1>")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://files.example.com/a")]
    [InlineData("myapp://product/123")]
    [InlineData("intent://scan/#Intent;scheme=zxing;end")]
    public void Validate_NonHttpScheme_IsRejectedOnTheWebUrl(string url)
    {
        List<RoutingRule> rules = [new RoutingRule { Id = "default", When = null, Then = new RuleAction { Action = RoutingActionKind.Web, Url = url } }];

        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(rules);

        Assert.Contains(errors, e => e.Path == "rules[0].then.url");
    }

    [Fact]
    public void Validate_NonHttpScheme_IsRejectedOnTheStoreUrlToo()
    {
        List<RoutingRule> rules =
        [
            new RoutingRule
            {
                Id = "default",
                When = null,
                Then = new RuleAction { Action = RoutingActionKind.StoreOnly, StoreUrl = "market://details?id=sk.example" },
            },
        ];

        Assert.Contains(RoutingRuleValidator.Validate(rules), e => e.Path == "rules[0].then.store_url");
    }

    [Fact]
    public void Validate_RelativeUrl_IsRejectedAsNotAbsolute()
    {
        List<RoutingRule> rules = [new RoutingRule { Id = "default", When = null, Then = new RuleAction { Action = RoutingActionKind.Web, Url = "/relative/path" } }];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].then.url", error.Path);
        Assert.Contains("absolute", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("https://evil.example.com/x")]
    [InlineData("//evil.example.com/x")]
    [InlineData("\\\\evil.example.com\\x")]
    public void Validate_DeeplinkPathThatIsReallyAnAbsoluteUrl_IsRejected(string deeplinkPath)
    {
        List<RoutingRule> rules =
        [
            new RoutingRule
            {
                Id = "default",
                When = null,
                Then = new RuleAction { Action = RoutingActionKind.AppOnly, DeeplinkPath = deeplinkPath },
            },
        ];

        Assert.Equal("rules[0].then.deeplink_path", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    [Fact]
    public void Validate_OrdinaryDeeplinkPath_IsAccepted()
    {
        List<RoutingRule> rules =
        [
            new RoutingRule
            {
                Id = "default",
                When = null,
                Then = new RuleAction { Action = RoutingActionKind.AppOnly, DeeplinkPath = "/product/123?variant=red" },
            },
        ];

        Assert.Empty(RoutingRuleValidator.Validate(rules));
    }

    [Fact]
    public void Validate_MissingAction_IsReportedOnThen()
    {
        List<RoutingRule> rules = [new RoutingRule { Id = "default", When = null, Then = null! }];

        Assert.Equal("rules[0].then", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    [Fact]
    public void Validate_UndefinedActionValue_IsReported()
    {
        List<RoutingRule> rules = [new RoutingRule { Id = "default", When = null, Then = new RuleAction { Action = (RoutingActionKind)77 } }];

        Assert.Equal("rules[0].then.action", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    [Fact]
    public void Validate_UndefinedInterstitialMode_IsReported()
    {
        List<RoutingRule> rules =
        [
            new RoutingRule
            {
                Id = "default",
                When = null,
                Then = new RuleAction { Action = RoutingActionKind.AppOnly, Interstitial = (InterstitialMode)77 },
            },
        ];

        Assert.Equal("rules[0].then.interstitial", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    // ---------------------------------------------------------------- A/B

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void Validate_VariantPercentOutsideOneToOneHundred_IsInvalid(int percent)
    {
        List<RoutingRule> rules =
        [
            Split("experiment", new AbVariant { Variant = "a", Percent = percent }),
            Rule("default", null),
        ];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].when.ab[0].percent", error.Path);
        Assert.Contains("between 1 and 100", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_VariantPercentagesSummingAboveOneHundred_IsInvalid()
    {
        List<RoutingRule> rules =
        [
            Split(
                "experiment",
                new AbVariant { Variant = "a", Percent = 60 },
                new AbVariant { Variant = "b", Percent = 60 }),
            Rule("default", null),
        ];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].when.ab", error.Path);
        Assert.Contains("must not exceed 100", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_VariantPercentagesSummingBelowOneHundred_IsAllowed()
    {
        List<RoutingRule> rules =
        [
            Split(
                "experiment",
                new AbVariant { Variant = "a", Percent = 10 },
                new AbVariant { Variant = "b", Percent = 10 }),
            Rule("default", null),
        ];

        Assert.Empty(RoutingRuleValidator.Validate(rules));
    }

    [Fact]
    public void Validate_DuplicateVariantNames_AreInvalid()
    {
        List<RoutingRule> rules =
        [
            Split(
                "experiment",
                new AbVariant { Variant = "a", Percent = 40 },
                new AbVariant { Variant = "A", Percent = 40 }),
            Rule("default", null),
        ];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].when.ab[1].variant", error.Path);
        Assert.Contains("Duplicate variant name", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_BlankVariantName_IsInvalid()
    {
        List<RoutingRule> rules = [Split("experiment", new AbVariant { Variant = "  ", Percent = 40 }), Rule("default", null)];

        Assert.Equal("rules[0].when.ab[0].variant", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    [Fact]
    public void Validate_NullVariant_IsInvalid()
    {
        AbVariant[] variants = [null!];
        List<RoutingRule> rules = [Split("experiment", variants), Rule("default", null)];

        Assert.Equal("rules[0].when.ab[0]", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    // ---------------------------------------------------------------- time windows

    [Theory]
    [InlineData(-1)]
    [InlineData(24)]
    [InlineData(99)]
    public void Validate_HourOutsideZeroToTwentyThree_IsInvalid(int hour)
    {
        List<RoutingRule> rules =
        [
            Window("campaign", new TimeWindowPredicate { HoursUtc = [hour] }),
            Rule("default", null),
        ];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].when.time_window.hours_utc[0]", error.Path);
        Assert.Contains("between 0 and 23", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(7)]
    public void Validate_DayOutsideZeroToSix_IsInvalid(int day)
    {
        List<RoutingRule> rules =
        [
            Window("campaign", new TimeWindowPredicate { DaysOfWeekUtc = [0, day] }),
            Rule("default", null),
        ];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].when.time_window.days_of_week_utc[1]", error.Path);
        Assert.Contains("between 0 (Sunday) and 6 (Saturday)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_HoursAndDaysAtTheBoundaries_AreAccepted()
    {
        List<RoutingRule> rules =
        [
            Window("campaign", new TimeWindowPredicate { HoursUtc = [0, 23], DaysOfWeekUtc = [0, 6] }),
            Rule("default", null),
        ];

        Assert.Empty(RoutingRuleValidator.Validate(rules));
    }

    [Fact]
    public void Validate_WindowEndingBeforeItStarts_IsInvalid()
    {
        DateTimeOffset from = new(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);
        List<RoutingRule> rules =
        [
            Window("campaign", new TimeWindowPredicate { From = from, To = from.AddSeconds(-1) }),
            Rule("default", null),
        ];

        Assert.Equal("rules[0].when.time_window.to", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    [Fact]
    public void Validate_EmptyWindow_IsInvalid()
    {
        DateTimeOffset from = new(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);
        List<RoutingRule> rules = [Window("campaign", new TimeWindowPredicate { From = from, To = from }), Rule("default", null)];

        Assert.Equal("rules[0].when.time_window.to", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    // ---------------------------------------------------------------- empty conditions

    [Fact]
    public void Validate_EmptyConditionInFrontOfOtherRules_IsRejectedAsACatchAll()
    {
        // "when": {} matches every client, so the rules after it — the default included — are dead.
        List<RoutingRule> rules =
        [
            Rule("everyone", new RuleCondition()),
            Rule("ios", new RuleCondition { Platform = ["ios"] }),
            Rule("default", null),
        ];

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));

        Assert.Equal("rules[0].when", error.Path);
        Assert.Contains("condition is empty", error.Message, StringComparison.Ordinal);
        Assert.Contains("omit \"when\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ConditionWhosePropertiesAllConstrainNothing_IsAlsoACatchAll()
    {
        // The engine skips empty lists, bound-less version predicates and component-less windows, so
        // this condition is as empty as "when": {} however full it looks.
        RuleCondition hollow = new()
        {
            Platform = [],
            Country = [],
            Region = [],
            Language = [],
            Channel = [],
            OsVersion = new VersionPredicate(),
            AppVersion = new VersionPredicate(),
            TimeWindow = new TimeWindowPredicate { HoursUtc = [], DaysOfWeekUtc = [] },
            Ab = [],
        };

        List<RoutingRule> rules = [Rule("hollow", hollow), Rule("default", null)];

        Assert.Equal("rules[0].when", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    [Fact]
    public void Validate_EmptyConditionIsNotADefaultRule()
    {
        // Only an absent "when" is the default. An empty one does not stand in for it.
        List<RoutingRule> rules = [Rule("everyone", new RuleCondition())];

        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(rules);

        Assert.Contains(errors, e => e.Path == "rules[0].when");
        Assert.Contains(errors, e => e.Path == "rules" && e.Message.Contains("default rule", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_EveryConditionPropertyOnItsOwn_IsEnoughToNotBeACatchAll()
    {
        // The guard against drift: a property added to RuleCondition (and to the engine) but forgotten
        // in the catch-all check would make a rule using only that property unsaveable. Every public
        // property must be listed here, with a value that constrains something.
        Dictionary<string, RuleCondition> single = new(StringComparer.Ordinal)
        {
            [nameof(RuleCondition.Platform)] = new() { Platform = ["ios"] },
            [nameof(RuleCondition.OsVersion)] = new() { OsVersion = new VersionPredicate { Gte = "17" } },
            [nameof(RuleCondition.AppVersion)] = new() { AppVersion = new VersionPredicate { Lt = "3.0" } },
            [nameof(RuleCondition.Country)] = new() { Country = ["SK"] },
            [nameof(RuleCondition.Region)] = new() { Region = ["BL"] },
            [nameof(RuleCondition.Language)] = new() { Language = ["sk"] },
            [nameof(RuleCondition.Channel)] = new() { Channel = [ChannelNames.Browser] },
            [nameof(RuleCondition.TimeWindow)] = new() { TimeWindow = new TimeWindowPredicate { HoursUtc = [9] } },
            [nameof(RuleCondition.Ab)] = new() { Ab = [new AbVariant { Variant = "a", Percent = 50 }] },

            // The CLI client checks the rules of a newer server too. "The condition is empty" would be wrong for them.
            [nameof(RuleCondition.Unknown)] = new() { Unknown = new(StringComparer.Ordinal) { ["weather"] = JsonElement.Parse("[]") } },
        };

        Assert.Equal(
            typeof(RuleCondition).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal),
            single.Keys.Order(StringComparer.Ordinal));

        foreach ((string property, RuleCondition when) in single)
        {
            IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate([Rule("only", when), Rule("default", null)]);

            Assert.True(errors.Count == 0, property + ": " + string.Join("; ", errors.Select(e => e.Path + " " + e.Message)));
        }
    }

    [Theory]
    [InlineData("from")]
    [InlineData("to")]
    [InlineData("days")]
    public void Validate_TimeWindowWithAnySingleComponent_ConstrainsTheRule(string component)
    {
        DateTimeOffset instant = new(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);
        TimeWindowPredicate window = component switch
        {
            "from" => new TimeWindowPredicate { From = instant },
            "to" => new TimeWindowPredicate { To = instant },
            _ => new TimeWindowPredicate { DaysOfWeekUtc = [1] },
        };

        Assert.Empty(RoutingRuleValidator.Validate([Window("campaign", window), Rule("default", null)]));
    }

    // ---------------------------------------------------------------- condition vocabulary

    [Fact]
    public void Validate_EveryPlatformAndChannelTheEngineCanReport_IsAccepted()
    {
        foreach (Platform platform in Enum.GetValues<Platform>())
        {
            Assert.Empty(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Platform = [PlatformNames.From(platform)] })));
        }

        foreach (ClientChannel channel in Enum.GetValues<ClientChannel>())
        {
            Assert.Empty(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Channel = [ChannelNames.From(channel)] })));
        }
    }

    [Fact]
    public void Validate_PlatformAndChannel_AreAcceptedAsLeniently_AsTheEngineMatchesThem()
    {
        // The engine trims an authored value and ignores its case, so "  IOS  " matches an iPhone and
        // must not be refused.
        Assert.Empty(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Platform = ["  IOS  "], Channel = ["In_App_FB"] })));
    }

    [Theory]
    [InlineData("iphone")]
    [InlineData("iOS 17")]
    [InlineData("mac")]
    public void Validate_UnknownPlatform_IsRejectedAtTheOffendingEntry(string platform)
    {
        RoutingValidationError error = Assert.Single(
            RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Platform = ["android", platform] })));

        Assert.Equal("rules[0].when.platform[1]", error.Path);
        Assert.Contains("Unknown platform", error.Message, StringComparison.Ordinal);
        Assert.Contains("ios, android, desktop, other", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("facebook")]
    [InlineData("in_app_myspace")]
    [InlineData("twitter")]
    public void Validate_UnknownChannel_IsRejectedAtTheOffendingEntry(string channel)
    {
        RoutingValidationError error = Assert.Single(
            RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Channel = [channel] })));

        Assert.Equal("rules[0].when.channel[0]", error.Path);
        Assert.Contains("Unknown channel", error.Message, StringComparison.Ordinal);
        Assert.Contains(ChannelNames.InAppFacebook, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Validate_BlankEntry_IsRejectedBecauseTheEngineSkipsIt(string? value)
    {
        // ["  "] is skipped by the engine, which leaves a list that can never match.
        RoutingValidationError error = Assert.Single(
            RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Language = [value!] })));

        Assert.Equal("rules[0].when.language[0]", error.Path);
        Assert.Contains("never match", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SK")]
    [InlineData("cz")]
    [InlineData(" AT ")]
    public void Validate_TwoLetterCountry_IsAccepted(string country)
    {
        Assert.Empty(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Country = [country] })));
    }

    [Theory]
    [InlineData("SVK")]
    [InlineData("Slovakia")]
    [InlineData("S1")]
    [InlineData("S")]
    public void Validate_CountryThatIsNotAnAlpha2Code_IsRejected(string country)
    {
        RoutingValidationError error = Assert.Single(
            RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Country = ["SK", country] })));

        Assert.Equal("rules[0].when.country[1]", error.Path);
        Assert.Contains("ISO 3166-1 alpha-2", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BL")]
    [InlineData("ki")]
    [InlineData("06")]
    [InlineData("ENG")]
    [InlineData("Q")]
    public void Validate_SubdivisionCode_IsAccepted(string region)
    {
        Assert.Empty(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Region = [region] })));
    }

    [Theory]
    [InlineData("SK-BL")]
    [InlineData("Bratislava")]
    [InlineData("B L")]
    public void Validate_RegionTheGeoIpDatabaseNeverReports_IsRejected(string region)
    {
        RoutingValidationError error = Assert.Single(
            RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Region = [region] })));

        Assert.Equal("rules[0].when.region[0]", error.Path);
        Assert.Contains("ISO 3166-2", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sk")]
    [InlineData("SK")]
    [InlineData("sk-SK")]
    [InlineData("sk_SK")]
    [InlineData("fil")]
    [InlineData("zh-Hant-TW")]
    public void Validate_LanguageTag_IsAccepted(string language)
    {
        Assert.Empty(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Language = [language] })));
    }

    [Theory]
    [InlineData("slovak")]
    [InlineData("s")]
    [InlineData("sk-")]
    [InlineData("*")]
    [InlineData("sk SK")]
    [InlineData("12")]
    public void Validate_LanguageThatIsNotATag_IsRejected(string language)
    {
        RoutingValidationError error = Assert.Single(
            RoutingRuleValidator.Validate(Conditioned(new RuleCondition { Language = [language] })));

        Assert.Equal("rules[0].when.language[0]", error.Path);
        Assert.Contains("language tag", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("18")]
    [InlineData("17.4.1")]
    [InlineData("3.4.1-beta")]
    [InlineData("2.0+build.7")]
    [InlineData(" 18.0 ")]
    public void Validate_NumericVersionBound_IsAccepted(string version)
    {
        Assert.Empty(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { OsVersion = new VersionPredicate { Gte = version } })));
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("17.x")]
    [InlineData("18..1")]
    [InlineData(".18")]
    [InlineData("-1")]
    [InlineData("")]
    [InlineData("  ")]
    public void Validate_VersionBoundTheComparerCannotRead_IsRejectedAtTheBound(string version)
    {
        RoutingValidationError error = Assert.Single(
            RoutingRuleValidator.Validate(Conditioned(new RuleCondition { AppVersion = new VersionPredicate { Lt = version } })));

        Assert.Equal("rules[0].when.app_version.lt", error.Path);
        Assert.Contains("is not a version", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_VersionLongerThanTheComparerAccepts_IsRejected()
    {
        string tooLong = string.Join('.', Enumerable.Repeat("1", 65));

        Assert.Equal(
            "rules[0].when.os_version.eq",
            Assert.Single(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { OsVersion = new VersionPredicate { Eq = tooLong } }))).Path);
    }

    [Theory]
    [InlineData(null, "18", null, "17", null)]
    [InlineData(null, null, "18", null, "18")]
    [InlineData(null, "18", null, "18", null)]
    [InlineData("16", "17", null, null, null)]
    [InlineData("18", null, null, "18", null)]
    [InlineData(null, "18.1", "18", "18.0.9", null)]
    public void Validate_VersionBoundsThatExcludeEveryVersion_AreRejected(string? eq, string? gte, string? gt, string? lt, string? lte)
    {
        VersionPredicate predicate = new() { Eq = eq, Gte = gte, Gt = gt, Lt = lt, Lte = lte };

        RoutingValidationError error = Assert.Single(
            RoutingRuleValidator.Validate(Conditioned(new RuleCondition { OsVersion = predicate })));

        Assert.Equal("rules[0].when.os_version", error.Path);
        Assert.Contains("exclude every version", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "18", null, null, "18")]
    [InlineData(null, "17", null, "18", null)]
    [InlineData(null, null, "17", "17.0.1", null)]
    [InlineData("18", "17", null, "19", null)]
    [InlineData("18.0", null, null, null, "18")]
    public void Validate_VersionBoundsThatLeaveARange_AreAccepted(string? eq, string? gte, string? gt, string? lt, string? lte)
    {
        VersionPredicate predicate = new() { Eq = eq, Gte = gte, Gt = gt, Lt = lt, Lte = lte };

        Assert.Empty(RoutingRuleValidator.Validate(Conditioned(new RuleCondition { OsVersion = predicate })));
    }

    // ---------------------------------------------------------------- size limits

    [Fact]
    public void Validate_MoreThanMaxRules_IsInvalid()
    {
        List<RoutingRule> rules = [];
        for (int i = 0; i < RoutingRuleValidator.MaxRules; i++)
        {
            rules.Add(Rule(string.Create(CultureInfo.InvariantCulture, $"r{i}"), new RuleCondition { Platform = ["ios"] }));
        }

        rules.Add(Rule("default", null));

        Assert.Equal(RoutingRuleValidator.MaxRules + 1, rules.Count);
        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(rules));
        Assert.Equal("rules", error.Path);
        Assert.Contains("at most 50 rules", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ExactlyMaxRules_IsValid()
    {
        List<RoutingRule> rules = [];
        for (int i = 0; i < RoutingRuleValidator.MaxRules - 1; i++)
        {
            rules.Add(Rule(string.Create(CultureInfo.InvariantCulture, $"r{i}"), new RuleCondition { Platform = ["ios"] }));
        }

        rules.Add(Rule("default", null));

        Assert.Equal(RoutingRuleValidator.MaxRules, rules.Count);
        Assert.Empty(RoutingRuleValidator.Validate(rules));
    }

    [Fact]
    public void Validate_AReferrerTemplateThatIsTooLong_IsInvalid()
    {
        // The edge node expands the template for each visit. The resolve index does not stop a long one that compresses well.
        RoutingRule Store(int length) => new()
        {
            Id = "default",
            Then = new RuleAction
            {
                Action = RoutingActionKind.StoreOnly,
                StoreUrl = "https://play.google.com/store/apps/details?id=sk.example",
                ReferrerTemplate = "a=b&".PadRight(length, 'c'),
            },
        };

        Assert.Empty(RoutingRuleValidator.Validate([Store(RoutingRuleValidator.MaxReferrerTemplateLength)]));

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate([Store(RoutingRuleValidator.MaxReferrerTemplateLength + 1)]));
        Assert.Equal("rules[0].then.referrer_template", error.Path);
        Assert.Contains("at most 2048 characters", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_RulesThatAreTogetherTooLong_AreInvalid()
    {
        // The resolve index limits a link only after the compression. The edge node reads the whole text again for each visit.
        static RoutingRule[] Rules(int countries) =>
        [
            Rule("a", new RuleCondition { Country = [.. Enumerable.Repeat("SK", countries)] }),
            Rule("default", null),
        ];

        int others = JsonSerializer.SerializeToUtf8Bytes(Rules(1), KyberwareDomainJsonContext.Default.RoutingRuleArray).Length;
        int most = 1 + ((RoutingRuleValidator.MaxJsonBytes - others) / "\"SK\",".Length);

        Assert.Empty(RoutingRuleValidator.Validate(Rules(most)));

        RoutingValidationError error = Assert.Single(RoutingRuleValidator.Validate(Rules(most + 1)));
        Assert.Equal("rules", error.Path);
        Assert.Contains("at most 64 KiB", error.Message, StringComparison.Ordinal);
    }

    /// <summary>For a client, each of these characters has one or two bytes. .NET can also write them as an escape sequence with six.</summary>
    [Theory]
    [InlineData('&', 60_000)]
    [InlineData('\u010d', 30_000)]
    public void Validate_TheLimitOfAllRulesTogether_CountsTheBytesThatAClientSends(char character, int count)
    {
        Assert.Empty(RoutingRuleValidator.Validate([Rule(new string(character, count), null)]));
        Assert.Equal("rules", Assert.Single(RoutingRuleValidator.Validate([Rule(new string(character, count * 11 / 10), null)])).Path);
    }

    [Fact]
    public void Validate_RulesThatAreTogetherTooLong_GetNoErrorForEachOfTheirValues()
    {
        // Each of these values is wrong. With an error for each of them, the answer would be many times as long as the request.
        RoutingRule[] rules =
        [
            Rule("a", new RuleCondition { Channel = [.. Enumerable.Repeat("a", 100_000)] }),
            Rule("default", null),
        ];

        Assert.Equal("rules", Assert.Single(RoutingRuleValidator.Validate(rules)).Path);
    }

    [Fact]
    public void Constants_MatchTheBindingContract()
    {
        Assert.Equal(50, RoutingRuleValidator.MaxRules);
        Assert.Equal(64 * 1024, RoutingRuleValidator.MaxJsonBytes);
    }

    // ---------------------------------------------------------------- several problems at once

    [Fact]
    public void Validate_SeveralProblems_ReportsEveryOneOfThem()
    {
        List<RoutingRule> rules =
        [
            new RoutingRule
            {
                Id = string.Empty,
                When = new RuleCondition { Ab = [new AbVariant { Variant = "a", Percent = 0 }] },
                Then = new RuleAction { Action = RoutingActionKind.Web, Url = "javascript:alert(1)" },
            },
        ];

        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(rules);

        Assert.Contains(errors, e => e.Path == "rules[0].id");
        Assert.Contains(errors, e => e.Path == "rules[0].when.ab[0].percent");
        Assert.Contains(errors, e => e.Path == "rules[0].then.url");
        Assert.Contains(errors, e => e.Path == "rules");
    }

    private static RoutingRule Rule(string id, RuleCondition? when) => new() { Id = id, When = when, Then = WebAction };

    private static RoutingRule Split(string id, params AbVariant[] variants) =>
        new() { Id = id, When = new RuleCondition { Ab = variants }, Then = WebAction };

    private static RoutingRule Window(string id, TimeWindowPredicate window) =>
        new() { Id = id, When = new RuleCondition { TimeWindow = window }, Then = WebAction };

    /// <summary>One conditioned rule in front of the default, so only the condition can be at fault.</summary>
    private static List<RoutingRule> Conditioned(RuleCondition when) => [Rule("conditioned", when), Rule("default", null)];
}
