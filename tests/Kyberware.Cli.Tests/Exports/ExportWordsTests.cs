using Kyberware.Cli.Exports;
using Kyberware.Cli.Tests.Commands.Export;

namespace Kyberware.Cli.Tests.Exports;

public sealed class ExportWordsTests
{
    /// <summary>The phrases of the server's six omission sentences, the raw clicks left out.</summary>
    private static readonly string[] ServerPhrases =
    [
        "API key hashes",
        "SDK keys",
        "webhook signing secrets",
        "the account hashes of app users",
        "signing keys",
    ];

    /// <summary>What export layout 1.0 leaves out without a word, in the order the line names it.</summary>
    private static readonly string[] Layout10Phrases =
    [
        "quarantined links",
        "revoked API keys",
        "SDK events (conversions and other app events)",
        "webhook delivery history",
        "link version history",
        "the pairings of apps with domains",
    ];

    [Theory]
    [InlineData("tenant.ndjson", "Workspace")]
    [InlineData("domains.ndjson", "Domains")]
    [InlineData("apps.ndjson", "Apps")]
    [InlineData("campaigns.ndjson", "Templates")]
    [InlineData("links.ndjson", "Links")]
    [InlineData("webhooks.ndjson", "Webhooks")]
    [InlineData("api_keys.ndjson", "API keys")]
    [InlineData("installs.ndjson", "Installs")]
    [InlineData("attributions.ndjson", "Attributions")]
    [InlineData("abuse_reports.ndjson", "Abuse reports")]
    [InlineData("audit_log.ndjson", "Audit log")]
    [InlineData("sdk_events.ndjson", "sdk_events.ndjson")]
    [InlineData("Links.ndjson", "Links.ndjson")]
    [InlineData("odd‮.ndjson", "odd�.ndjson")]
    public void Each_file_has_its_label_and_an_unknown_one_its_name(string entry, string label)
    {
        Assert.Equal(label, ExportWords.Label(entry));
    }

    [Theory]
    [InlineData("sdk_keys: omitted entirely, for the same reason.", "sdk_keys")]
    [InlineData("  api_keys.hash : the hash is omitted: always.", "api_keys.hash")]
    [InlineData("A sentence without a colon.", "A sentence without a colon.")]
    [InlineData(" spaced out ", "spaced out")]
    [InlineData("odd‮: hidden", "odd�")]
    public void The_identifier_of_an_omission_is_the_text_before_its_first_colon(string omission, string identifier)
    {
        Assert.Equal(identifier, ExportWords.OmissionIdentifier(omission));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(": a reason without a name")]
    public void A_blank_identifier_is_none(string omission)
    {
        Assert.Null(ExportWords.OmissionIdentifier(omission));
    }

    [Fact]
    public void Layout_1_0_names_the_server_s_omissions_then_what_it_leaves_out_without_a_word()
    {
        IReadOnlyList<string> phrases = ExportWords.Omissions(ExportArchives.ServerOmissions, "1.0");

        Assert.Equal([.. ServerPhrases, .. Layout10Phrases], phrases);
    }

    [Fact]
    public void Another_layout_names_only_the_manifest_s_omissions()
    {
        Assert.Equal(ServerPhrases, ExportWords.Omissions(ExportArchives.ServerOmissions, "2.0"));
        Assert.Empty(ExportWords.Omissions([], "2.0"));
        Assert.Empty(ExportWords.Omissions([], null));
    }

    [Fact]
    public void A_manifest_without_omissions_still_gets_the_gaps_of_layout_1_0()
    {
        Assert.Equal(Layout10Phrases, ExportWords.Omissions([], "1.0"));
    }

    [Theory]
    [InlineData("sdk_events: the app events are not exported.", "SDK events (conversions and other app events)")]
    [InlineData("app_domains: the pairings are not exported.", "the pairings of apps with domains")]
    [InlineData("webhook_deliveries: the history is not exported.", "webhook delivery history")]
    [InlineData("link_versions: the history is not exported.", "link version history")]
    public void A_gap_the_manifest_names_one_day_is_named_once_in_the_manifest_s_place(string omission, string phrase)
    {
        IReadOnlyList<string> phrases = ExportWords.Omissions([.. ExportArchives.ServerOmissions, omission], "1.0");

        Assert.Single(phrases, candidate => candidate == phrase);
        Assert.Equal(phrase, phrases[ServerPhrases.Length]);
        Assert.Equal(ServerPhrases.Length + Layout10Phrases.Length, phrases.Count);
    }

    [Fact]
    public void An_unknown_identifier_is_named_as_it_is_and_a_repeat_once()
    {
        IReadOnlyList<string> phrases = ExportWords.Omissions(
            ["claim_codes: short-lived.", "claim_codes: said twice.", "sdk_keys: omitted.", "A sentence without a colon"],
            "2.0");

        Assert.Equal(["claim_codes", "SDK keys", "A sentence without a colon"], phrases);
    }

    [Fact]
    public void The_raw_clicks_have_no_phrase_of_their_own()
    {
        Assert.Empty(ExportWords.Omissions(["click_events: the raw click stream is not in this archive."], "2.0"));
    }

    [Fact]
    public void The_raw_clicks_are_found_by_their_identifier()
    {
        Assert.True(ExportWords.OmitsRawClicks(ExportArchives.ServerOmissions));
        Assert.True(ExportWords.OmitsRawClicks([" click_events : gone."]));
        Assert.False(ExportWords.OmitsRawClicks(["sdk_keys: omitted.", "The click_events are kept."]));
        Assert.False(ExportWords.OmitsRawClicks([]));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("a", "a")]
    [InlineData("a|b", "a and b")]
    [InlineData("a|b|c", "a, b and c")]
    [InlineData("API key hashes|SDK keys|signing keys", "API key hashes, SDK keys and signing keys")]
    public void Phrases_are_joined_as_a_sentence_does(string phrases, string joined)
    {
        Assert.Equal(joined, ExportWords.Join(phrases.Split('|', StringSplitOptions.RemoveEmptyEntries)));
    }
}
