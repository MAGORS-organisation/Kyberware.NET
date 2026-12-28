using Kyberware.Cli.Exports;
using Kyberware.Cli.Tests.Commands.Export;

namespace Kyberware.Cli.Tests.Exports;

public sealed class ExportWordsTests
{
    /// <summary>The phrases of the server's omission sentences, the raw clicks left out.</summary>
    private static readonly string[] ServerPhrases =
    [
        "API key hashes",
        "SDK keys",
        "revoked API keys",
        "webhook signing secrets",
        "webhook delivery history",
        "quarantined links",
        "link version history",
        "domain check history",
        "the account hashes of app users",
        "the instance operator's ids in the audit log",
        "SDK events (conversions and other app events)",
        "login hints",
        "claim codes",
        "signing keys",
    ];

    /// <summary>What a server can leave out without a word, in the order the line names it.</summary>
    private static readonly string[] UnnamedPhrases =
    [
        "quarantined links",
        "revoked API keys",
        "SDK events (conversions and other app events)",
        "webhook delivery history",
        "link version history",
        "domain check history",
    ];

    /// <summary>The phrases of <see cref="ExportArchives.FewerOmissions"/>.</summary>
    private static readonly string[] FewerPhrases = [.. ServerPhrases.Except(UnnamedPhrases)];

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
    public void Layout_2_0_names_each_omission_of_the_server_once()
    {
        Assert.Equal(ServerPhrases, ExportWords.Omissions(ExportArchives.ServerOmissions, "2.0"));
    }

    [Fact]
    public void Layout_2_0_names_what_the_server_leaves_out_without_a_word_after_its_omissions()
    {
        Assert.Equal([.. FewerPhrases, .. UnnamedPhrases], ExportWords.Omissions(ExportArchives.FewerOmissions, "2.0"));
    }

    [Fact]
    public void Another_layout_names_only_the_manifest_s_omissions()
    {
        Assert.Equal(ServerPhrases, ExportWords.Omissions(ExportArchives.ServerOmissions, "3.0"));
        Assert.Empty(ExportWords.Omissions([], "3.0"));
        Assert.Empty(ExportWords.Omissions([], null));
    }

    [Fact]
    public void A_manifest_without_omissions_still_gets_the_gaps_of_layout_2_0()
    {
        Assert.Equal(UnnamedPhrases, ExportWords.Omissions([], "2.0"));
    }

    [Theory]
    [InlineData("sdk_events: the app events are not exported.", "SDK events (conversions and other app events)")]
    [InlineData("webhook_deliveries: the history is not exported.", "webhook delivery history")]
    [InlineData("link_versions: the history is not exported.", "link version history")]
    [InlineData("links.quarantined_at: the links are not exported.", "quarantined links")]
    [InlineData("api_keys.revoked_at: the keys are not exported.", "revoked API keys")]
    [InlineData("domain_verifications: the history is not exported.", "domain check history")]
    public void A_gap_that_the_manifest_names_is_named_once_in_the_manifest_s_place(string omission, string phrase)
    {
        IReadOnlyList<string> phrases = ExportWords.Omissions([.. ExportArchives.FewerOmissions, omission], "2.0");

        Assert.Single(phrases, candidate => candidate == phrase);
        Assert.Equal(phrase, phrases[FewerPhrases.Length]);
        Assert.Equal(FewerPhrases.Length + UnnamedPhrases.Length, phrases.Count);
    }

    [Fact]
    public void An_unknown_identifier_is_named_as_it_is_and_a_repeat_once()
    {
        IReadOnlyList<string> phrases = ExportWords.Omissions(
            ["push_tokens: short-lived.", "push_tokens: said twice.", "sdk_keys: omitted.", "A sentence without a colon"],
            "3.0");

        Assert.Equal(["push_tokens", "SDK keys", "A sentence without a colon"], phrases);
    }

    /// <summary>A server up to 1.0.0-a3 gives a different reason, and a later one does not have this column anymore.</summary>
    [Fact]
    public void The_account_hashes_of_an_older_server_have_the_same_phrase()
    {
        IReadOnlyList<string> phrases = ExportWords.Omissions(
            [
                "installs.login_key_hash: the keyed account hash is omitted. It is a pseudonymous identifier of an end user and is"
                    + " not part of a tenant's own data.",
            ],
            "1.0");

        Assert.Equal(["the account hashes of app users"], phrases);
    }

    [Fact]
    public void The_raw_clicks_have_no_phrase_of_their_own()
    {
        Assert.Empty(ExportWords.Omissions(["click_events: the raw click stream is not in this archive."], "3.0"));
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
