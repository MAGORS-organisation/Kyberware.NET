using System.Text.Json.Nodes;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Domains;

public sealed class DomainStateTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    [Theory]
    [InlineData("verified", true, "Verified", "active", "verified 2026-11-30 09:15", false)]
    [InlineData("verified", false, "Verified", "switched off", "verified 2026-11-30 09:15", false)]
    [InlineData("pending", false, "Pending", "waiting for DNS", "waiting for the TXT record", true)]
    [InlineData("pending", true, "Pending", "active, ownership not verified", "waiting for the TXT record", false)]
    [InlineData("none", true, "NotRequired", "active", "not required on this server", false)]
    [InlineData("none", false, "NotRequired", "switched off", "not required on this server", false)]
    public void Ownership_and_activity_give_the_status_words(
        string ownership,
        bool isActive,
        string state,
        string status,
        string ownershipText,
        bool waitingForDns)
    {
        DomainResponse domain = DomainTestData.Domain(json =>
        {
            json["is_active"] = isActive;
            if (ownership == "verified")
            {
                json["ownership_verified_at"] = "2026-11-30T09:15:00+00:00";
            }

            if (ownership != "none")
            {
                json["ownership_txt_host"] = DomainTestData.TxtHost;
                json["ownership_txt_value"] = DomainTestData.TxtValue;
            }
        });

        Assert.Equal(Enum.Parse<OwnershipState>(state), DomainState.Ownership(domain));
        Assert.Equal(status, DomainState.Describe(domain));
        Assert.Equal(ownershipText, DomainState.OwnershipText(domain, Utc));
        Assert.Equal(waitingForDns, DomainState.IsWaitingForDns(domain));
    }

    [Fact]
    public void A_verification_time_counts_even_without_the_record_fields()
    {
        DomainResponse domain = DomainTestData.Domain(json => json["ownership_verified_at"] = "2026-11-30T09:15:00+00:00");

        Assert.Equal(OwnershipState.Verified, DomainState.Ownership(domain));
    }

    [Fact]
    public void The_ownership_time_is_shown_in_the_local_zone()
    {
        DomainResponse domain = DomainTestData.Read<DomainResponse>(DomainTestData.VerifiedObject());
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test/Plus2", TimeSpan.FromHours(2), "Plus 2", "Plus 2");

        Assert.Equal("verified 2026-11-30 11:15", DomainState.OwnershipText(domain, zone));
    }

    [Theory]
    [InlineData("ok", "ok", "ok", false)]
    [InlineData("pending", "pending", "pending", false)]
    [InlineData("failed", "ok", "ok", true)]
    [InlineData("ok", " FAILED ", "pending", true)]
    [InlineData("ok", "ok", "failed", true)]
    public void A_failed_stored_check_is_found(string tls, string aasa, string assetlinks, bool failed)
    {
        DomainResponse domain = DomainTestData.Domain(json =>
        {
            json["tls_status"] = tls;
            json["aasa_status"] = aasa;
            json["assetlinks_status"] = assetlinks;
        });

        Assert.Equal(failed, DomainState.HasFailedCheck(domain));
    }

    [Theory]
    [InlineData("ok", "ok")]
    [InlineData("warning", "warning")]
    [InlineData("failed", "failed")]
    [InlineData("pending", "not checked")]
    [InlineData("OK", "ok")]
    [InlineData("skipped", "skipped")]
    public void Check_statuses_have_display_words(string status, string word)
    {
        Assert.Equal(word, DomainState.CheckWord(status));
    }

    [Theory]
    [InlineData("dns", "DNS")]
    [InlineData("tls", "HTTPS")]
    [InlineData("aasa", "Apple file")]
    [InlineData("assetlinks", "Android file")]
    [InlineData("ownership", "DNS ownership")]
    [InlineData("TLS", "HTTPS")]
    [InlineData("caa", "caa")]
    public void Check_kinds_have_display_names(string kind, string name)
    {
        Assert.Equal(name, DomainState.KindName(kind));
    }

    [Fact]
    public void The_default_is_the_first_domain_marked_default()
    {
        DomainResponse[] domains =
        [
            Domain(LinkFixtures.LinkHost, LinkFixtures.DomainId, isDefault: false),
            Domain(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: true),
            Domain("third.example.net", "0193a7c2-0000-7000-8000-00000000d003", isDefault: true),
        ];

        Assert.Equal(LinkFixtures.OtherHost, DomainState.DefaultOf(domains)?.Host);
    }

    [Fact]
    public void The_only_domain_is_the_default_even_when_not_marked()
    {
        DomainResponse[] domains = [Domain(LinkFixtures.LinkHost, LinkFixtures.DomainId, isDefault: false)];

        Assert.Equal(LinkFixtures.LinkHost, DomainState.DefaultOf(domains)?.Host);
    }

    [Fact]
    public void Several_domains_without_a_mark_and_no_domain_have_no_default()
    {
        DomainResponse[] several =
        [
            Domain(LinkFixtures.LinkHost, LinkFixtures.DomainId, isDefault: false),
            Domain(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false),
        ];

        Assert.Null(DomainState.DefaultOf(several));
        Assert.Null(DomainState.DefaultOf([]));
    }

    private static DomainResponse Domain(string host, string id, bool isDefault)
    {
        JsonObject json = LinkFixtures.DomainObject(host, id, isDefault);
        return DomainTestData.Read<DomainResponse>(json);
    }
}
