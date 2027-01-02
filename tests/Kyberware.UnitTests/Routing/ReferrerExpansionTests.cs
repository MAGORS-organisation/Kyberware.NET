using System.Globalization;
using CsCheck;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Links;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;
using Kyberware.UnitTests.Links;
using Xunit;

namespace Kyberware.UnitTests.Routing;

/// <summary>
/// The install referrer of a template is the same as in 1.0.0-a3, for each template and for each value without a brace.
/// The method <see cref="ReferrerOfA3"/> is a copy of the code of that release.
/// </summary>
public sealed class ReferrerExpansionTests
{
    private const string Store = "https://play.google.com/store/apps/details?id=sk.example";
    private const string ClickId = "01J8Z3Q4R5T6V7W8X9Y0Z1A2B3";

    private static readonly string[] UtmKeys = ["utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content"];

    private static readonly Gen<string> ValueGen = Gen.OneOf<string>(
        Gen.Const(string.Empty),
        Gen.String[Gen.Char["ab =&%+č€"], 0, 12],
        Gen.Select(Gen.Char["xž="], Gen.Int[200, 600]).Select((letter, count) => new string(letter, count)));

    private static readonly Gen<string> TemplateGen = Gen.OneOf<string>(
            "{click_id}",
            "{CLICK_ID}",
            "{utm_source}",
            "{Utm_Medium}",
            "{utm_campaign}",
            "{utm_term}",
            "{utm_content}",
            "{link_id}",
            "{unknown}",
            "{",
            "}",
            "{{link_id}}",
            "&",
            "&",
            "&dl_cid=",
            "&dl_cid={click_id}",
            "&utm_source=",
            "=",
            "=",
            " ",
            "key",
            "ž")
        .Array[1, 40]
        .Select(static parts => string.Concat(parts));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("&&")]
    [InlineData("dl_cid={click_id}&c={utm_campaign}&l={link_id}")]
    [InlineData("dl_cid={click_id}&s={utm_source}&m={utm_medium}")]
    [InlineData("DL_CID={CLICK_ID}&{utm_source}={utm_source}&x={{utm_medium}}&t={utm_term}")]
    [InlineData("{utm_source}{utm_medium}{utm_campaign}{utm_term}{utm_content}{link_id}{click_id}")]
    public void BuildStoreUrl_Android_HasTheReferrerOfA3(string? template)
    {
        string[] texts = ["", "poster", "a=b", "=", "a&b", "ž €", new string('c', 255), new string('ž', 255), new string('c', 600)];

        foreach (string text in texts)
        {
            AssertSame(template, [text, "print", text, "", text], TestClients.FullConsent);
            AssertSame(template, ["poster", text, "", text, "x"], TestClients.NoConsent);
        }
    }

    [Fact]
    public void BuildStoreUrl_Android_HasTheReferrerOfA3ForEachTemplate() =>
        Gen.Select(TemplateGen, ValueGen.Array[UtmKeys.Length], Gen.Bool).Sample(
            (template, values, consent) =>
                AssertSame(template, values, consent ? TestClients.FullConsent : TestClients.NoConsent),
            iter: 20_000);

    private static void AssertSame(string? template, string[] values, ConsentDecision consent)
    {
        LinkSnapshot link = TestLinks.Snapshot(androidStoreUrl: Store, utm: TestLinks.Map([.. UtmKeys.Zip(values)]));
        RoutingDecision decision = new()
        {
            Kind = DecisionKind.Store,
            MatchedRuleId = "default",
            Action = RoutingActionKind.StoreOnly,
            ReferrerTemplate = template,
        };

        string url = RoutingUrlBuilder.BuildStoreUrl(decision, link, TestClients.Client(Platform.Android), ClickId, consent);

        string? referrer = ReferrerOfA3(template, link, consent.AllowClickIdLinking ? ClickId : string.Empty);
        string expected = referrer is null ? Store : $"{Store}&referrer={referrer}";

        // The edge node and the simulation do not use a URL that is too long, so its text can be a different one.
        Assert.Equal(expected.Length > TargetUrlPolicy.MaxUrlLength, url.Length > TargetUrlPolicy.MaxUrlLength);

        if (expected.Length <= TargetUrlPolicy.MaxUrlLength)
        {
            Assert.Equal(expected, url);
        }
    }

    private static string? ReferrerOfA3(string? template, LinkSnapshot link, string clickId)
    {
        List<string> segments = [];

        foreach (string raw in (string.IsNullOrWhiteSpace(template) ? RoutingUrlBuilder.DefaultReferrerTemplate : template)
            .Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string segment = raw.Replace("{click_id}", clickId, StringComparison.OrdinalIgnoreCase);

            foreach (string key in UtmKeys)
            {
                segment = segment.Replace("{" + key + "}", link.Utm.GetValueOrDefault(key, string.Empty), StringComparison.OrdinalIgnoreCase);
            }

            segment = segment.Replace("{link_id}", link.Id.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
            int equals = segment.IndexOf('=');

            // A pair with a click identifier that is longer than the whole referrer is not in it anymore.
            if (segment.Length > 0
                && (equals < 0 || equals != segment.Length - 1)
                && !(IsClickId(segment) && segment.Length > RoutingUrlBuilder.MaxEncodedReferrerLength))
            {
                segments.Add(segment);
            }
        }

        if (segments.Count == 0)
        {
            return null;
        }

        int length = Uri.EscapeDataString(string.Join('&', segments)).Length;

        for (int i = segments.Count - 1; i >= 0 && length > RoutingUrlBuilder.MaxEncodedReferrerLength; i--)
        {
            if (!IsClickId(segments[i]))
            {
                length -= Uri.EscapeDataString(segments[i]).Length + 3;
                segments[i] = string.Empty;
            }
        }

        return Uri.EscapeDataString(string.Join('&', segments.Where(static segment => segment.Length > 0)));

        static bool IsClickId(string segment) => segment.Split('=')[0].Trim().Equals("dl_cid", StringComparison.OrdinalIgnoreCase);
    }
}
