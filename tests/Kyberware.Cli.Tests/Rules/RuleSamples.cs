using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

/// <summary>Rule sets and documents shared by the rules tests.</summary>
internal static class RuleSamples
{
    public const string IosStore = "https://apps.apple.com/app/id123456789";

    public const string PlayStore = "https://play.google.com/store/apps/details?id=com.example.shop";

    public const string Target = "https://shop.example.com/autumn";

    /// <summary>The example of the spec (§3.1) without its header.</summary>
    public const string AutumnYaml = """
        rules:
          - id: ios
            when:
              platform:
                - ios
            then:
              action: app_or_store
              deeplink_path: /campaign/autumn
              store_url: https://apps.apple.com/app/id123456789
          - id: android-sk-cz
            when:
              platform:
                - android
              country:
                - SK
                - CZ
            then:
              action: app_or_store
              store_url: https://play.google.com/store/apps/details?id=com.example.shop
          - id: default
            then:
              action: web
              url: https://shop.example.com/autumn
        """;

    /// <summary>The rules of <see cref="AutumnYaml"/>.</summary>
    public static RoutingRule[] Autumn() =>
    [
        new RoutingRule
        {
            Id = "ios",
            When = new RuleCondition { Platform = ["ios"] },
            Then = new RuleAction { Action = RoutingActionKind.AppOrStore, DeeplinkPath = "/campaign/autumn", StoreUrl = IosStore },
        },
        new RoutingRule
        {
            Id = "android-sk-cz",
            When = new RuleCondition { Platform = ["android"], Country = ["SK", "CZ"] },
            Then = new RuleAction { Action = RoutingActionKind.AppOrStore, StoreUrl = PlayStore },
        },
        Default(),
    ];

    /// <summary>The default rule: a web rule without a condition.</summary>
    public static RoutingRule Default(string url = Target, string id = "default") =>
        new() { Id = id, Then = new RuleAction { Action = RoutingActionKind.Web, Url = url } };

    /// <summary>A web rule with a condition.</summary>
    public static RoutingRule Web(string id, RuleCondition when, string url = "https://example.com/other") =>
        new() { Id = id, When = when, Then = new RuleAction { Action = RoutingActionKind.Web, Url = url } };

    /// <summary>A rule set of one conditional rule and the default rule.</summary>
    public static RoutingRule[] WithCondition(RuleCondition when) => [Web("first", when), Default()];

    /// <summary>A registered app.</summary>
    public static AppResponse App(
        string platform,
        string bundleId,
        string? storeId = null,
        string? storeUrl = null,
        Guid? id = null) =>
        new()
        {
            Id = id ?? Guid.Parse("3f2b8c1e-0000-4000-8000-000000000001"),
            TenantId = Guid.Parse("3f2b8c1e-0000-4000-8000-0000000000ff"),
            Platform = platform,
            BundleId = bundleId,
            StoreId = storeId,
            StoreUrl = storeUrl,
            CreatedAt = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero),
        };

    /// <summary>Reads a document that must have no problems.</summary>
    public static IReadOnlyList<RoutingRule> ReadValid(string yaml)
    {
        RulesParseResult result = RulesYaml.Read(yaml);
        Assert.Empty(result.Problems);
        Assert.NotNull(result.Rules);
        return result.Rules;
    }
}
