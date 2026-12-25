using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Tests.Rules;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary>
/// A Dynamic Link becomes a link that sends each visitor where Firebase sent them. The rules are run with the
/// routing engine and the validator of the server, not compared with a copy of them.
/// </summary>
public sealed class FirebaseLinkMapperTests
{
    private const string DeepLink = FirebaseTestSupport.DeepLink;

    private const string Desktop = "https://www.example.com/desktop";

    private const string IosPage = "https://m.example.com/ios";

    private const string AndroidPage = "https://m.example.com/android";

    private static readonly (FirebaseField Field, string Value) Ios = (FirebaseField.IosBundleId, "com.example.shop");

    private static readonly (FirebaseField Field, string Value) Android = (FirebaseField.AndroidPackage, "com.example.shop");

    private static readonly (FirebaseField Field, string Value) StoreId = (FirebaseField.AppStoreId, "123456789");

    /// <summary>A value for every field that no other field has, so a value that got lost shows.</summary>
    private static readonly Dictionary<FirebaseField, string> Values = new()
    {
        [FirebaseField.ShortLink] = "https://example.page.link/abcd",
        [FirebaseField.DeepLink] = "https://shop.example.com/product/42",
        [FirebaseField.AndroidPackage] = "com.example.droid",
        [FirebaseField.AndroidFallback] = AndroidPage,
        [FirebaseField.AndroidMinimumVersion] = "7700",
        [FirebaseField.IosBundleId] = "com.example.phone",
        [FirebaseField.IosFallback] = IosPage,
        [FirebaseField.IosCustomScheme] = "shopscheme",
        [FirebaseField.IpadFallback] = "https://m.example.com/ipad",
        [FirebaseField.IpadBundleId] = "com.example.tablet",
        [FirebaseField.AppStoreId] = "123456789",
        [FirebaseField.IosMinimumVersion] = "8.8.1",
        [FirebaseField.ForcedRedirect] = "1",
        [FirebaseField.DesktopFallback] = Desktop,
        [FirebaseField.SocialTitle] = "Social title",
        [FirebaseField.SocialDescription] = "Social text",
        [FirebaseField.SocialImage] = "https://img.example.com/1.png",
        [FirebaseField.UtmSource] = "source-1",
        [FirebaseField.UtmMedium] = "medium-1",
        [FirebaseField.UtmCampaign] = "campaign-1",
        [FirebaseField.UtmTerm] = "term-1",
        [FirebaseField.UtmContent] = "content-1",
        [FirebaseField.ItunesAt] = "at-1",
        [FirebaseField.ItunesCt] = "ct-1",
        [FirebaseField.ItunesMt] = "mt-1",
        [FirebaseField.ItunesPt] = "pt-1",
        [FirebaseField.Archived] = "true",
        [FirebaseField.LinkName] = "Name of the link",
        [FirebaseField.CreatedAt] = "2024-05-06 07:08:09 UTC",
    };

    /// <summary>The fields that decide together which rules a link gets. Every combination of them is tried.</summary>
    private static readonly FirebaseField[] RuleFields =
    [
        FirebaseField.AndroidPackage, FirebaseField.AndroidFallback, FirebaseField.IosBundleId, FirebaseField.IosFallback,
        FirebaseField.IosCustomScheme, FirebaseField.IpadFallback, FirebaseField.IpadBundleId, FirebaseField.AppStoreId,
        FirebaseField.ForcedRedirect, FirebaseField.DesktopFallback, FirebaseField.ItunesCt,
    ];

    [Fact]
    public void Every_field_has_a_place_or_is_named_as_not_imported()
    {
        Assert.Equal(Enum.GetValues<FirebaseField>(), Values.Keys.Order());

        AppResponse registered = RuleSamples.App("ios", Values[FirebaseField.IosBundleId], "999");
        foreach ((FirebaseRow row, bool known) in EveryCombination().SelectMany(row => new[] { (row, false), (row, true) }))
        {
            bool ios = row[FirebaseField.IosBundleId] is not null;
            FirebaseMapping mapping = FirebaseLinkMapper.Map(row, ios && known ? registered : null, null, activateArchived: false);
            foreach (FirebaseField field in Values.Keys.Where(field => row[field] is not null))
            {
                // Two values are neither: the URL scheme, when the registered app is known and the import compares the
                // two, and a forced redirect without an iOS app, for which Firebase had no preview page to skip.
                bool neither = (field == FirebaseField.IosCustomScheme && ios && known) || (field == FirebaseField.ForcedRedirect && !ios);
                bool named = mapping.NotImported.Contains(field);

                Assert.True(
                    neither ? !named : named != HasPlace(field, mapping.Link),
                    FirebaseFields.Name(field) + (named ? " is named and in " : " is not in ") + mapping.Link.ToJsonString());
            }

            Assert.Equal(mapping.NotImported.Order(), mapping.NotImported);
        }
    }

    [Fact]
    public void Every_mapped_rule_set_is_valid()
    {
        foreach (FirebaseRow row in EveryCombination())
        {
            CreateLinkRequest link = Request(FirebaseLinkMapper.Map(row, null, null, activateArchived: false));

            bool needsRules = RuleFields.Any(field => row[field] is not null && field is FirebaseField.AndroidPackage
                or FirebaseField.AndroidFallback or FirebaseField.IosBundleId or FirebaseField.IosFallback or FirebaseField.DesktopFallback);
            Assert.Equal(needsRules, link.RoutingRules.Count > 0);
            Assert.True(!needsRules || RoutingRuleValidator.IsValid(link.RoutingRules), JsonSerializer.Serialize(link, KyberwareJson.Default));
            Assert.Null(RoutingRuleValidator.ValidateDeeplinkPath(link.DeeplinkPath));
        }
    }

    [Fact]
    public void A_value_that_changes_nothing_is_not_named()
    {
        FirebaseMapping mapping = Map(
            Ios,
            (FirebaseField.IosFallback, IosPage),
            (FirebaseField.IpadFallback, IosPage),
            (FirebaseField.IpadBundleId, "com.example.shop"),
            (FirebaseField.IosMinimumVersion, "0"),
            (FirebaseField.AndroidMinimumVersion, "0"),
            (FirebaseField.ForcedRedirect, "0"));

        Assert.Empty(mapping.NotImported);
    }

    [Fact]
    public void The_rules_send_each_client_where_firebase_sent_it()
    {
        const string AppStore = "https://apps.apple.com/app/id123456789";
        const string GooglePlay = "https://play.google.com/store/apps/details?id=com.example.shop";

        // Both apps: the store of the phone, and the deep link everywhere else.
        AssertRoutes(
            Map(Ios, StoreId, Android),
            ios: ("app-ios", DecisionKind.Interstitial, AppStore),
            android: ("app-android", DecisionKind.Interstitial, GooglePlay),
            desktop: ("default", DecisionKind.Web, DeepLink));

        // A fallback link replaces the store.
        AssertRoutes(
            Map(Ios, StoreId, Android, (FirebaseField.IosFallback, IosPage), (FirebaseField.AndroidFallback, AndroidPage)),
            ios: ("app-ios", DecisionKind.AppDirect, IosPage),
            android: ("app-android", DecisionKind.AppDirect, AndroidPage),
            desktop: ("default", DecisionKind.Web, DeepLink));

        // The desktop link is for other platforms only.
        AssertRoutes(
            Map(Ios, StoreId, Android, (FirebaseField.DesktopFallback, Desktop)),
            ios: ("app-ios", DecisionKind.Interstitial, AppStore),
            android: ("app-android", DecisionKind.Interstitial, GooglePlay),
            desktop: ("default", DecisionKind.Web, Desktop));

        // An iOS app without an App Store id: the browser shows the deep link, also next to a desktop link.
        AssertRoutes(
            Map(Ios),
            ios: ("app-ios", DecisionKind.AppDirect, DeepLink),
            android: ("default", DecisionKind.Web, DeepLink),
            desktop: ("default", DecisionKind.Web, DeepLink));
        AssertRoutes(
            Map(Ios, (FirebaseField.DesktopFallback, Desktop)),
            ios: ("app-ios", DecisionKind.AppDirect, DeepLink),
            android: ("android-web", DecisionKind.Web, DeepLink),
            desktop: ("default", DecisionKind.Web, Desktop));

        // One app only: the other phone opens the deep link in its browser.
        AssertRoutes(
            Map(Android),
            ios: ("default", DecisionKind.Web, DeepLink),
            android: ("app-android", DecisionKind.Interstitial, GooglePlay),
            desktop: ("default", DecisionKind.Web, DeepLink));

        // No app at all.
        AssertRoutes(
            Map(),
            ios: ("default", DecisionKind.Web, DeepLink),
            android: ("default", DecisionKind.Web, DeepLink),
            desktop: ("default", DecisionKind.Web, DeepLink));
        AssertRoutes(
            Map((FirebaseField.IosFallback, IosPage), (FirebaseField.DesktopFallback, Desktop)),
            ios: ("ios-web", DecisionKind.Web, IosPage),
            android: ("android-web", DecisionKind.Web, DeepLink),
            desktop: ("default", DecisionKind.Web, Desktop));

        // A forced redirect skips the interstitial on iOS only, as the preview page of Firebase.
        AssertRoutes(
            Map(Ios, StoreId, Android, (FirebaseField.ForcedRedirect, "1")),
            ios: ("app-ios", DecisionKind.Store, AppStore),
            android: ("app-android", DecisionKind.Interstitial, GooglePlay),
            desktop: ("default", DecisionKind.Web, DeepLink));
    }

    [Fact]
    public void A_link_that_needs_no_rules_sends_none_so_that_a_template_can_have_them()
    {
        Assert.False(Map().Link.ContainsKey("routing_rules"));
        Assert.False(Map((FirebaseField.DesktopFallback, DeepLink)).Link.ContainsKey("routing_rules"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Enable forced redirect? (efr)", "1")]
    [InlineData("iOS fallback link (ifl)", IosPage)]
    [InlineData("Desktop fallback link (ofl)", Desktop)]
    public void An_installed_app_keeps_its_deep_link(string? column, string? value)
    {
        List<(FirebaseField Field, string Value)> cells = [Ios, StoreId, Android];
        if (column is not null && FirebaseFields.TryMatch(column, out FirebaseField field))
        {
            cells.Add((field, value!));
        }

        LinkSnapshot link = Snapshot(Map([.. cells]));

        foreach (Platform platform in new[] { Platform.Ios, Platform.Android })
        {
            // The control plane gives the app its deep link when the rule that matches has one of these actions.
            RoutingDecision decision = Decide(link, platform, ClientChannel.NativeApp);
            Assert.True(decision.Action is RoutingActionKind.AppOnly or RoutingActionKind.AppOrStore, decision.MatchedRuleId);
            Assert.Equal("/product/42", decision.DeeplinkPath ?? link.DeeplinkPath);
        }
    }

    [Theory]
    [InlineData("https://shop.example.com/open?url=https://b.example/p/1", "/open?url=https%3A//b.example/p/1")]
    [InlineData("https://shop.example.com/šaty/ľan?q=ž#ň", "/%C5%A1aty/%C4%BEan?q=%C5%BE#%C5%88")]
    [InlineData("https://shop.example.com/a?b=c&d=%2F#part/2", "/a?b=c&d=%2F#part/2")]
    [InlineData("https://shop.example.com/a b?c=\\d", "/a%20b?c=%5Cd")]
    [InlineData("https://shop.example.com/a/../b", "/b")]
    [InlineData("https://shop.example.com//p/1", "/%2Fp/1")]
    [InlineData("https://shop.example.com?id=7", "/?id=7")]
    [InlineData("https://shop.example.com/", null)]
    [InlineData("https://shop.example.com", null)]
    public void The_deep_link_path_passes_the_server_check(string deepLink, string? expected)
    {
        string? path = Request(Map(Ios, (FirebaseField.DeepLink, deepLink))).DeeplinkPath;

        Assert.Equal(expected, path);
        Assert.Null(RoutingRuleValidator.ValidateDeeplinkPath(path));
        Uri original = new(deepLink);
        Assert.Equal(
            Uri.UnescapeDataString(original.PathAndQuery + original.Fragment),
            Uri.UnescapeDataString(path ?? "/"));
    }

    [Fact]
    public void Without_an_app_there_is_no_deep_link_path() => Assert.False(Map().Link.ContainsKey("deeplink_path"));

    [Fact]
    public void The_app_store_id_of_the_file_wins_over_the_registered_app()
    {
        AppResponse ios = RuleSamples.App("ios", "com.example.shop", "999");
        AppResponse android = RuleSamples.App("android", "com.example.shop", storeUrl: "https://store.example.com/shop");
        (FirebaseField Field, string Value)[] tokens =
        [
            (FirebaseField.ItunesAt, "at 1"), (FirebaseField.ItunesCt, "sale&more"), (FirebaseField.ItunesMt, "8"), (FirebaseField.ItunesPt, "42"),
        ];

        FirebaseMapping fromFile = FirebaseLinkMapper.Map(
            FirebaseTestSupport.Read([Ios, StoreId, Android, .. tokens]), ios, android, activateArchived: false);
        FirebaseMapping fromApp = FirebaseLinkMapper.Map(FirebaseTestSupport.Read([Ios, .. tokens]), ios, null, activateArchived: false);

        Assert.Equal(
            ["https://apps.apple.com/app/id123456789?pt=42&at=at%201&ct=sale%26more&mt=8", "https://store.example.com/shop", null],
            Request(fromFile).RoutingRules.Select(rule => rule.Then.StoreUrl));
        Assert.Empty(fromFile.NotImported);

        // The page of the registered app is not made of the App Store id of the link, so its tokens stay out.
        Assert.Equal("https://apps.apple.com/app/id999", Request(fromApp).RoutingRules[0].Then.StoreUrl);
        Assert.Equal(tokens.Select(token => token.Field), fromApp.NotImported);

        // Neither the link nor the registered app knows a store page.
        FirebaseMapping noPage = FirebaseLinkMapper.Map(
            FirebaseTestSupport.Read(Ios), RuleSamples.App("ios", "com.example.shop"), null, activateArchived: false);
        Assert.Equal(RoutingActionKind.AppOnly, Request(noPage).RoutingRules[0].Then.Action);
    }

    [Fact]
    public void The_description_keeps_the_old_address_and_what_a_desktop_link_replaced()
    {
        Assert.Equal(
            "Firebase Dynamic Link https://example.page.link/abcd.",
            Request(Map()).Description);
        Assert.Equal(
            "Firebase Dynamic Link https://example.page.link/abcd, created 2024-05-06 07:08:09 UTC. Deep link: " + DeepLink + ".",
            Request(Map((FirebaseField.CreatedAt, "2024-05-06 07:08:09 UTC"), (FirebaseField.DesktopFallback, Desktop))).Description);
    }

    [Fact]
    public void A_link_is_known_again_by_the_old_address_in_its_description()
    {
        FirebaseRow row = FirebaseTestSupport.Read();
        Assert.All(
            [Map(), Map((FirebaseField.CreatedAt, "2024-05-06")), Map((FirebaseField.DesktopFallback, Desktop))],
            mapping => Assert.True(FirebaseLinkMapper.IsMadeFrom(Link(Request(mapping).Description), row)));

        // All of these can have the slug of the row, but none is the link of this Dynamic Link.
        Assert.All(
            [
                "Firebase Dynamic Link https://example.page.link/aBcD.",
                "Firebase Dynamic Link https://example.page.link/abcd/x/abcd.",
                "Firebase Dynamic Link https://other.page.link/abcd.",
                "Replaces https://example.page.link/abcd.",
                null,
            ],
            description => Assert.False(FirebaseLinkMapper.IsMadeFrom(Link(description), row), description));

        static LinkResponse Link(string? description)
        {
            JsonObject link = LinkFixtures.LinkObject("abcd");
            link["description"] = description;
            return Assert.IsType<LinkResponse>(link.Deserialize<LinkResponse>(KyberwareJson.Default));
        }
    }

    [Fact]
    public void An_archived_link_is_switched_off_unless_archived_links_are_activated()
    {
        FirebaseRow archived = FirebaseTestSupport.Read((FirebaseField.Archived, "true"));

        Assert.False(Request(FirebaseLinkMapper.Map(archived, null, null, activateArchived: false)).IsActive);
        Assert.True(Request(FirebaseLinkMapper.Map(archived, null, null, activateArchived: true)).IsActive);
        Assert.True(Request(Map()).IsActive);
    }

    /// <summary>A row for every combination of <see cref="RuleFields"/>, each with all the other fields.</summary>
    private static IEnumerable<FirebaseRow> EveryCombination()
    {
        for (int combination = 0; combination < 1 << RuleFields.Length; combination++)
        {
            Dictionary<FirebaseField, string> cells = new(Values);
            for (int i = 0; i < RuleFields.Length; i++)
            {
                if ((combination & (1 << i)) == 0)
                {
                    cells.Remove(RuleFields[i]);
                }
            }

            FirebaseRow row = new(new ImportRow(2), cells);
            Assert.True(row.IsUsable, row.Row.Detail);
            yield return row;
        }
    }

    /// <summary>Whether the value of a field of <see cref="Values"/> is in a link.</summary>
    private static bool HasPlace(FirebaseField field, JsonObject link)
    {
        JsonArray rules = link["routing_rules"] as JsonArray ?? [];
        JsonNode? Rule(string id) => rules.FirstOrDefault(rule => (string?)rule!["id"] == id);
        return field switch
        {
            FirebaseField.ShortLink => (string?)link["slug"] == "abcd",
            FirebaseField.AndroidPackage => Rule("app-android") is not null,
            FirebaseField.IosBundleId => Rule("app-ios") is not null,
            FirebaseField.ForcedRedirect => (string?)Rule("app-ios")?["then"]?["interstitial"] == "never",
            FirebaseField.Archived => link["is_active"] is { } active && !(bool)active,
            _ => Texts(link).Any(text => text.Contains(Values[field], StringComparison.Ordinal)),
        };
    }

    /// <summary>Every string in a document.</summary>
    private static IEnumerable<string> Texts(JsonNode? node) => node switch
    {
        JsonObject members => members.SelectMany(member => Texts(member.Value)),
        JsonArray items => items.SelectMany(Texts),
        JsonValue value when value.TryGetValue(out string? text) => [text],
        _ => [],
    };

    private static FirebaseMapping Map(params (FirebaseField Field, string Value)[] cells) =>
        FirebaseLinkMapper.Map(FirebaseTestSupport.Read(cells), null, null, activateArchived: false);

    /// <summary>The link as the server reads it.</summary>
    private static CreateLinkRequest Request(FirebaseMapping mapping)
    {
        JsonObject link = (JsonObject)mapping.Link.DeepClone();
        link["domain_id"] = LinkFixtures.DomainId;
        return Assert.IsType<CreateLinkRequest>(link.Deserialize<CreateLinkRequest>(KyberwareJson.Default));
    }

    /// <summary>The link as the edge reads it; the server makes the default rule for a link without rules.</summary>
    private static LinkSnapshot Snapshot(FirebaseMapping mapping)
    {
        CreateLinkRequest link = Request(mapping);
        return new LinkSnapshot
        {
            Id = 1,
            TenantId = Guid.Empty,
            DomainId = link.DomainId,
            Slug = link.Slug!,
            TargetUrl = link.TargetUrl,
            DeeplinkPath = link.DeeplinkPath,
            RoutingRules = link.RoutingRules.Count > 0 ? link.RoutingRules : [RuleSamples.Default(link.TargetUrl)],
            Og = link.Og ?? OgMeta.Empty,
            Utm = link.Utm,
            IsActive = link.IsActive,
            TenantConsentMode = ConsentMode.Off,
        };
    }

    private static RoutingDecision Decide(LinkSnapshot link, Platform platform, ClientChannel channel) =>
        new RoutingEngine(TimeProvider.System).Evaluate(link.RoutingRules, Client(platform, channel), ConsentDecision.Denied("test"), string.Empty);

    private static ClientContext Client(Platform platform, ClientChannel channel) =>
        ClientContext.Empty with { Platform = platform, Channel = channel, ReceivedAt = DateTimeOffset.UnixEpoch };

    /// <summary>Asserts the rule, the kind of answer and the address without the app, for a browser on each platform.</summary>
    private static void AssertRoutes(
        FirebaseMapping mapping,
        (string Rule, DecisionKind Kind, string Url) ios,
        (string Rule, DecisionKind Kind, string Url) android,
        (string Rule, DecisionKind Kind, string Url) desktop)
    {
        LinkSnapshot link = Snapshot(mapping);
        Assert.Equal(ios, Route(Platform.Ios));
        Assert.Equal(android, Route(Platform.Android));
        Assert.Equal(desktop, Route(Platform.Desktop));

        (string Rule, DecisionKind Kind, string Url) Route(Platform platform)
        {
            ClientContext client = Client(platform, ClientChannel.Browser);
            RoutingDecision decision = Decide(link, platform, ClientChannel.Browser);
            string url = decision.Action == RoutingActionKind.AppOrStore
                ? RoutingUrlBuilder.BuildStoreUrl(decision, link, client, string.Empty)
                : RoutingUrlBuilder.BuildWebUrl(decision, link, client, string.Empty);
            return (decision.MatchedRuleId, decision.Kind, url);
        }
    }
}
