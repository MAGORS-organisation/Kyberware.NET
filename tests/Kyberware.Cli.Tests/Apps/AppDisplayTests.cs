using System.Text.Json.Nodes;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Apps;

public sealed class AppDisplayTests
{
    [Theory]
    [InlineData("ios", "iOS")]
    [InlineData("IOS", "iOS")]
    [InlineData("android", "Android")]
    [InlineData(" Android ", "Android")]
    [InlineData("web", "web")]
    public void Platforms_are_named_as_people_write_them(string platform, string expected)
    {
        Assert.Equal(expected, AppDisplay.PlatformName(platform));
    }

    [Fact]
    public void The_title_is_the_platform_and_the_bundle_id()
    {
        Assert.Equal("iOS · com.example.shop", AppDisplay.Title(App(WorkspaceFixtures.IosAppObject())));
        Assert.Equal("Android · com.example.shop", AppDisplay.Title(App(WorkspaceFixtures.AndroidAppObject())));
    }

    [Fact]
    public void The_title_shows_invisible_characters_of_a_bundle_id()
    {
        Assert.Equal(
            "iOS · " + WorkspaceFixtures.InjectionBundleRevealed,
            AppDisplay.Title(App(WorkspaceFixtures.InjectionAppObject())));
    }

    [Fact]
    public void A_bundle_id_no_other_app_has_is_the_reference()
    {
        AppResponse ios = App(WorkspaceFixtures.IosAppObject());
        AppResponse other = App(WorkspaceFixtures.AndroidAppObject("com.example.other"));

        Assert.Equal("com.example.shop", AppDisplay.Reference(ios, [ios, other]));
        Assert.Equal("com.example.other", AppDisplay.Reference(other, [ios, other]));
    }

    [Fact]
    public void A_bundle_id_shared_with_the_other_platform_gets_the_platform_prefix()
    {
        AppResponse ios = App(WorkspaceFixtures.IosAppObject());
        AppResponse android = App(WorkspaceFixtures.AndroidAppObject("COM.example.shop"));

        Assert.Equal("ios:com.example.shop", AppDisplay.Reference(ios, [ios, android]));
        Assert.Equal("android:COM.example.shop", AppDisplay.Reference(android, [ios, android]));
    }

    [Fact]
    public void A_bundle_id_shared_with_an_app_of_the_same_platform_gives_the_id()
    {
        AppResponse ios = App(WorkspaceFixtures.IosAppObject());
        AppResponse twin = App(WorkspaceFixtures.IosAppObject("com.Example.shop", WorkspaceFixtures.OtherAppId));
        AppResponse android = App(WorkspaceFixtures.AndroidAppObject());

        Assert.Equal(WorkspaceFixtures.IosAppId, AppDisplay.Reference(ios, [ios, twin, android]));
        Assert.Equal(WorkspaceFixtures.OtherAppId, AppDisplay.Reference(twin, [ios, twin, android]));
        Assert.Equal("android:com.example.shop", AppDisplay.Reference(android, [ios, twin, android]));
    }

    [Fact]
    public void An_unknown_app_list_gives_the_platform_prefix()
    {
        Assert.Equal("ios:com.example.shop", AppDisplay.Reference(App(WorkspaceFixtures.IosAppObject()), null));
        Assert.Equal("android:com.example.shop", AppDisplay.Reference(App(WorkspaceFixtures.AndroidAppObject()), null));
    }

    [Fact]
    public void The_app_itself_is_not_its_own_twin()
    {
        AppResponse ios = App(WorkspaceFixtures.IosAppObject());

        Assert.Equal("com.example.shop", AppDisplay.Reference(ios, [ios, ios]));
        Assert.Equal("com.example.shop", AppDisplay.Reference(ios, []));
    }

    [Theory]
    [InlineData("ios")]
    [InlineData("android")]
    public void A_bundle_id_outside_the_grammar_gives_the_id(string platform)
    {
        AppResponse app = App(WorkspaceFixtures.InjectionAppObject(platform));

        Assert.Equal(WorkspaceFixtures.InjectionAppId, AppDisplay.Reference(app, null));
        Assert.Equal(WorkspaceFixtures.InjectionAppId, AppDisplay.Reference(app, [app]));
    }

    [Fact]
    public void The_grammar_is_the_one_of_the_platform()
    {
        AppResponse ios = App(WorkspaceFixtures.IosAppObject("com.example.shop-lite"));
        AppResponse android = App(WorkspaceFixtures.AndroidAppObject("com.example.shop-lite"));

        Assert.Equal("com.example.shop-lite", AppDisplay.Reference(ios, [ios]));
        Assert.Equal(WorkspaceFixtures.AndroidAppId, AppDisplay.Reference(android, [android]));
    }

    [Fact]
    public void An_app_of_another_platform_is_named_by_its_id()
    {
        JsonObject json = WorkspaceFixtures.IosAppObject();
        json["platform"] = "web";

        Assert.Equal(WorkspaceFixtures.IosAppId, AppDisplay.Reference(App(json), null));
    }

    [Fact]
    public void The_apple_app_id_joins_the_team_id_and_the_bundle_id()
    {
        Assert.Equal("ABCDE12345.com.example.shop", AppDisplay.AppleAppId(App(WorkspaceFixtures.IosAppObject())));
        Assert.Null(AppDisplay.AppleAppId(App(WorkspaceFixtures.IosAppObject(teamId: null))));
        Assert.Null(AppDisplay.AppleAppId(App(WorkspaceFixtures.AndroidAppObject())));
    }

    [Fact]
    public void A_store_url_is_shown_as_it_is_and_its_state_is_set()
    {
        AppResponse app = App(WorkspaceFixtures.IosAppObject(storeId: null, storeUrl: " https://apps.apple.com/sk/app/shop/id1 "));

        Assert.Equal("https://apps.apple.com/sk/app/shop/id1", AppDisplay.StoreText(app));
        Assert.Equal("set", AppDisplay.StoreState(app));
    }

    [Theory]
    [InlineData("123456789")]
    [InlineData("id123456789")]
    public void A_numeric_app_store_id_gives_the_derived_app_store_page(string storeId)
    {
        AppResponse app = App(WorkspaceFixtures.IosAppObject(storeId: storeId));

        Assert.Equal(WorkspaceFixtures.AppStoreUrl + " (derived)", AppDisplay.StoreText(app));
        Assert.Equal("derived", AppDisplay.StoreState(app));
    }

    [Fact]
    public void An_android_app_gets_the_derived_google_play_page()
    {
        AppResponse app = App(WorkspaceFixtures.AndroidAppObject());

        Assert.Equal(WorkspaceFixtures.PlayStoreUrl + " (derived)", AppDisplay.StoreText(app));
        Assert.Equal("derived", AppDisplay.StoreState(app));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("shop")]
    [InlineData("id")]
    public void An_ios_app_without_a_store_url_or_numeric_id_has_its_store_page_missing(string? storeId)
    {
        AppResponse app = App(WorkspaceFixtures.IosAppObject(storeId: storeId));

        Assert.Equal(AppDisplay.Missing, AppDisplay.StoreText(app));
        Assert.Equal("missing", AppDisplay.StoreText(app));
        Assert.Equal("missing", AppDisplay.StoreState(app));
    }

    [Theory]
    [InlineData("ios", "123456789", "https://apps.apple.com/sk/app/shop/id1", "set")]
    [InlineData("ios", null, "   ", "missing")]
    [InlineData("ios", "id123456789", "   ", "derived")]
    [InlineData("android", null, "https://play.google.com/store/apps/details?id=com.example.shop&hl=sk", "set")]
    [InlineData("android", null, null, "derived")]
    [InlineData("web", "123456789", null, "missing")]
    public void The_store_state_is_derived_or_missing_exactly_when_the_store_text_is(
        string platform,
        string? storeId,
        string? storeUrl,
        string expected)
    {
        JsonObject json = WorkspaceFixtures.IosAppObject(storeId: storeId, storeUrl: storeUrl);
        json["platform"] = platform;
        AppResponse app = App(json);
        string text = AppDisplay.StoreText(app);

        string state = AppDisplay.StoreState(app);

        Assert.Equal(expected, state);
        Assert.Equal(text.EndsWith(AppDisplay.DerivedSuffix, StringComparison.Ordinal), state == "derived");
        Assert.Equal(text == AppDisplay.Missing, state == "missing");
    }

    private static AppResponse App(JsonObject json) => WorkspaceFixtures.Read<AppResponse>(json);
}
