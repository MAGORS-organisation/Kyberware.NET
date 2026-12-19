using System.Text.Json.Nodes;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Domains;

public sealed class VerificationReportTests
{
    private const string Notice = "Association file changes can take up to seven days to reach devices.";

    private const string Apple = "/.well-known/apple-app-site-association";

    private const string Android = "/.well-known/assetlinks.json";

    [Fact]
    public void The_checks_are_printed_as_a_checklist_with_hints_and_the_notice()
    {
        using OutputCapture output = new(OutputFormat.Table);
        DomainVerificationResponse response = Response(
            Notice,
            DomainTestData.Check("dns", "ok", "go.example.com resolves to 203.0.113.10."),
            DomainTestData.Check("tls", "failed", "HTTPS did not answer.", "tls.unreachable"),
            DomainTestData.Check("aasa", "failed", "The file answered 404.", "well_known.status", "well_known.content_type"),
            DomainTestData.Check("assetlinks", "ok"));

        VerificationSummary summary = VerificationReport.Write(output.Writer, response, Active(), apps: null, TimeZoneInfo.Utc);

        Assert.Equal(
            [
                string.Empty,
                "Checks of go.example.com  2026-12-01 11:58",
                "  ✓ DNS            go.example.com resolves to 203.0.113.10.",
                "  ✗ HTTPS          HTTPS did not answer.",
                "                   next  Make sure https://go.example.com answers with a valid certificate from a public certificate authority.",
                "  ✗ Apple file     The file answered 404.",
                "                   next  Make " + Apple + " on go.example.com answer with status 200; the Kyberware edge serves it when the host points at it.",
                "                   next  Serve " + Apple + " as application/json.",
                "  ✓ Android file   ok",
                "· " + Notice,
            ],
            output.StdoutLines);
        Assert.Empty(output.StderrLines);
        Assert.Equal(new VerificationSummary(Ok: false, Failed: 2, Warnings: 0, Total: 4), summary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_an_app_paired_with_the_domain_the_notice_is_left_out(bool appElsewhere)
    {
        using OutputCapture output = new(OutputFormat.Table);
        AppResponse[] apps = appElsewhere ? [App(LinkFixtures.AppObject(domainId: LinkFixtures.OtherDomainId))] : [];
        DomainVerificationResponse response = Response(Notice, DomainTestData.Check("dns", "ok"));

        VerificationReport.Write(output.Writer, response, Active(), apps, TimeZoneInfo.Utc);

        Assert.Equal("Checks of go.example.com  2026-12-01 11:58", output.StdoutLines[1]);
        Assert.DoesNotContain(output.StdoutLines, line => line.Contains(Notice, StringComparison.Ordinal));
        Assert.Empty(output.StderrLines);
    }

    [Fact]
    public void An_app_paired_with_the_domain_keeps_the_notice()
    {
        using OutputCapture output = new(OutputFormat.Table);
        AppResponse[] apps =
        [
            App(LinkFixtures.AppObject(domainId: LinkFixtures.OtherDomainId)),
            App(LinkFixtures.AppObject("android", "com.example.shop", LinkFixtures.AndroidAppId, storeId: null)),
        ];
        DomainVerificationResponse response = Response(Notice, DomainTestData.Check("dns", "ok"));

        VerificationReport.Write(output.Writer, response, Active(), apps, TimeZoneInfo.Utc);

        Assert.Equal("· " + Notice, output.StdoutLines[^1]);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public void Machine_formats_print_neither_the_checklist_nor_the_notice(string format)
    {
        using OutputCapture output = new(Enum.Parse<OutputFormat>(format, ignoreCase: true));
        DomainVerificationResponse response = Response(Notice, DomainTestData.Check("tls", "failed", "HTTPS did not answer.", "tls.unreachable"));

        VerificationSummary summary = VerificationReport.Write(output.Writer, response, Active(), apps: null, TimeZoneInfo.Utc);

        Assert.Empty(output.Stdout);
        Assert.Empty(output.Stderr);
        Assert.Equal(new VerificationSummary(Ok: false, Failed: 1, Warnings: 0, Total: 1), summary);
    }

    [Fact]
    public void Warnings_are_tolerated_and_counted()
    {
        DomainVerificationResponse response = Response(
            null,
            DomainTestData.Check("dns", "ok"),
            DomainTestData.Check("assetlinks", "warning", "Upload key.", "well_known.upload_certificate"),
            DomainTestData.Check("aasa", "warning", "Odd."));

        Assert.Equal(new VerificationSummary(Ok: true, Failed: 0, Warnings: 2, Total: 3), VerificationReport.Summarize(response));
    }

    [Fact]
    public void A_run_the_server_did_not_call_ok_does_not_pass()
    {
        JsonObject answer = DomainTestData.VerificationObject(null, DomainTestData.Check("dns", "ok"));
        answer["ok"] = false;

        Assert.False(VerificationReport.Summarize(DomainTestData.Read<DomainVerificationResponse>(answer)).Ok);
    }

    [Fact]
    public void An_answer_without_checks_prints_no_checklist_and_counts_nothing()
    {
        using OutputCapture output = new(OutputFormat.Table);

        VerificationSummary summary = VerificationReport.Write(output.Writer, Response(null), Active(), apps: null, TimeZoneInfo.Utc);

        Assert.Empty(output.Stdout);
        Assert.Equal(new VerificationSummary(Ok: true, Failed: 0, Warnings: 0, Total: 0), summary);
    }

    [Theory]
    [InlineData("ok", "Done")]
    [InlineData("warning", "Attention")]
    [InlineData("failed", "Failed")]
    [InlineData("pending", "Open")]
    [InlineData("FAILED", "Failed")]
    public void Each_status_has_its_mark(string status, string mark)
    {
        ChecklistItem item = VerificationReport.Item(Check("dns", status), Active(), null);

        Assert.Equal(Enum.Parse<ChecklistMark>(mark), item.Mark);
    }

    [Theory]
    [InlineData("dns", "DNS")]
    [InlineData("tls", "HTTPS")]
    [InlineData("aasa", "Apple file")]
    [InlineData("assetlinks", "Android file")]
    [InlineData("ownership", "DNS ownership")]
    public void Each_kind_is_named(string kind, string label)
    {
        Assert.Equal(label, VerificationReport.Item(Check(kind, "ok"), Active(), null).Label);
    }

    [Fact]
    public void Without_a_detail_the_status_word_is_the_text()
    {
        Assert.Equal("not checked", VerificationReport.Item(Check("tls", "pending"), Active(), null).Text);
    }

    [Fact]
    public void A_check_shows_at_most_three_hints_once_each()
    {
        VerificationCheckResult check = Check(
            "aasa",
            "failed",
            "well_known.redirect",
            "well_known.redirect",
            "dns.txt_mismatch",
            "unknown.code",
            "well_known.status",
            "well_known.content_type",
            "well_known.malformed");

        ChecklistItem item = VerificationReport.Item(check, Active(), null);

        Assert.Equal(
            [
                ("next", "Serve " + Apple + " on go.example.com directly, without a redirect."),
                ("next", "Make " + Apple + " on go.example.com answer with status 200; the Kyberware edge serves it when the host points at it."),
                ("next", "Serve " + Apple + " as application/json."),
            ],
            item.Details);
    }

    [Theory]
    [InlineData("dns.unresolved", "dns", true, "Create a DNS record (A, AAAA or CNAME) for go.example.com that points at your Kyberware edge.")]
    [InlineData("dns.private_address", "dns", true, "Point go.example.com at a public address of your Kyberware edge; phones cannot reach private addresses.")]
    [InlineData("dns.internal_name", "dns", true, "Use a public domain name; internal names cannot serve links.")]
    [InlineData("tls.unreachable", "tls", true, "Make sure https://go.example.com answers with a valid certificate from a public certificate authority.")]
    [InlineData("well_known.redirect", "aasa", true, "Serve " + Apple + " on go.example.com directly, without a redirect.")]
    [InlineData("well_known.redirect", "assetlinks", true, "Serve " + Android + " on go.example.com directly, without a redirect.")]
    [InlineData("well_known.status", "aasa", true, "Make " + Apple + " on go.example.com answer with status 200; the Kyberware edge serves it when the host points at it.")]
    [InlineData("well_known.status", "assetlinks", false, "The edge serves " + Android + " only for active domains. Switch go.example.com on with kyberware domains edit go.example.com --activate.")]
    [InlineData("well_known.content_type", "assetlinks", true, "Serve " + Android + " as application/json.")]
    [InlineData("well_known.malformed", "aasa", true, "Let the Kyberware edge serve " + Apple + ", or fix its JSON.")]
    [InlineData("well_known.appid_mismatch", "aasa", true, "Check the team id and bundle id of your iOS apps: kyberware apps list.")]
    [InlineData("well_known.appid_mismatch", "assetlinks", true, "Check the SHA-256 fingerprints of your Android apps: kyberware apps list.")]
    [InlineData("well_known.upload_certificate", "assetlinks", true, "Declare the Play App Signing fingerprint: kyberware apps edit <app> --play-signing-fingerprints <sha256>.")]
    public void Each_code_has_its_hint(string code, string kind, bool isActive, string hint)
    {
        DomainResponse domain = DomainTestData.Domain(json => json["is_active"] = isActive);

        Assert.Equal(hint, VerificationReport.Hint(code, kind, domain, androidAppReference: null));
    }

    [Theory]
    [InlineData("dns.txt_mismatch", "ownership")]
    [InlineData("caa.missing", "dns")]
    [InlineData("well_known.status", "dns")]
    [InlineData("well_known.appid_mismatch", "tls")]
    public void Other_codes_have_no_hint(string code, string kind)
    {
        Assert.Null(VerificationReport.Hint(code, kind, Active(), androidAppReference: null));
    }

    [Fact]
    public void The_play_signing_hint_names_the_android_app_paired_with_the_domain()
    {
        AppResponse ios = App(LinkFixtures.AppObject(bundleId: "com.example.ios"));
        AppResponse android = App(LinkFixtures.AppObject("android", "com.example.shop", LinkFixtures.AndroidAppId, storeId: null));
        VerificationCheckResult check = Check("assetlinks", "warning", "well_known.upload_certificate");

        string? reference = VerificationReport.AndroidAppReference(Active(), [ios, android]);
        ChecklistItem item = VerificationReport.Item(check, Active(), reference);

        Assert.Equal("com.example.shop", reference);
        Assert.Equal(
            [("next", "Declare the Play App Signing fingerprint: kyberware apps edit com.example.shop --play-signing-fingerprints <sha256>.")],
            item.Details);
    }

    [Fact]
    public void An_android_app_paired_with_another_domain_or_unknown_apps_leave_the_placeholder()
    {
        AppResponse elsewhere = App(LinkFixtures.AppObject(
            "android", "com.example.shop", LinkFixtures.AndroidAppId, storeId: null, domainId: LinkFixtures.OtherDomainId));

        Assert.Null(VerificationReport.AndroidAppReference(Active(), [elsewhere]));
        Assert.Null(VerificationReport.AndroidAppReference(Active(), null));
    }

    private static DomainResponse Active() => DomainTestData.Domain();

    private static AppResponse App(JsonObject json) => DomainTestData.Read<AppResponse>(json);

    private static VerificationCheckResult Check(string kind, string status, params string[] codes) =>
        DomainTestData.Read<VerificationCheckResult>(DomainTestData.Check(kind, status, null, codes));

    private static DomainVerificationResponse Response(string? notice, params JsonObject[] checks) =>
        DomainTestData.Read<DomainVerificationResponse>(DomainTestData.VerificationObject(notice, checks));
}
