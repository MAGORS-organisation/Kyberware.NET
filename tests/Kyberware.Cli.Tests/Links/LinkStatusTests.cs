using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Links;

public sealed class LinkStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeZoneInfo Central = FixedTimeProvider.CentralTestZone();

    [Fact]
    public void An_active_link_has_no_warning()
    {
        LinkResponse link = LinkTestSupport.Link();

        Assert.Equal(LinkStatus.Active, LinkStatus.Of(link, Now));
        Assert.Null(LinkStatus.ServeWarning(link, Now, Central));
    }

    [Fact]
    public void Quarantine_comes_before_every_other_state()
    {
        LinkResponse link = LinkTestSupport.Link(json =>
        {
            json["quarantined_at"] = "2026-11-30T08:00:00+00:00";
            json["is_active"] = false;
            json["starts_at"] = "2027-01-01T00:00:00+00:00";
        });

        Assert.Equal(LinkStatus.Quarantined, LinkStatus.Of(link, Now));
        Assert.Equal(
            "The link is quarantined because of an abuse report, so the edge answers 410 Gone to every client.",
            LinkStatus.ServeWarning(link, Now, Central));
    }

    [Fact]
    public void Archived_comes_before_scheduled_and_expired()
    {
        LinkResponse link = LinkTestSupport.Link(json =>
        {
            json["is_active"] = false;
            json["starts_at"] = "2027-01-01T00:00:00+00:00";
            json["expires_at"] = "2026-01-01T00:00:00+00:00";
        });

        Assert.Equal(LinkStatus.Archived, LinkStatus.Of(link, Now));
        Assert.Equal("The link is archived, so the edge answers 404 to every client.", LinkStatus.ServeWarning(link, Now, Central));
    }

    [Fact]
    public void A_link_is_scheduled_before_its_start_and_active_from_the_start_instant()
    {
        LinkResponse link = LinkTestSupport.Link(json => json["starts_at"] = "2026-12-24T17:00:00+00:00");
        DateTimeOffset start = new(2026, 12, 24, 17, 0, 0, TimeSpan.Zero);

        Assert.Equal(LinkStatus.Scheduled, LinkStatus.Of(link, start.AddTicks(-1)));
        Assert.Equal(LinkStatus.Active, LinkStatus.Of(link, start));
        Assert.Equal(
            "The link starts at 2026-12-24 18:00; until then the edge answers 404.",
            LinkStatus.ServeWarning(link, Now, Central));
    }

    [Fact]
    public void A_link_expires_at_its_expiry_instant()
    {
        LinkResponse link = LinkTestSupport.Link(json => json["expires_at"] = "2026-11-30T23:00:00+00:00");
        DateTimeOffset expiry = new(2026, 11, 30, 23, 0, 0, TimeSpan.Zero);

        Assert.Equal(LinkStatus.Active, LinkStatus.Of(link, expiry.AddTicks(-1)));
        Assert.Equal(LinkStatus.Expired, LinkStatus.Of(link, expiry));
        Assert.Equal(
            "The link expired at 2026-12-01 00:00; the edge now answers 404.",
            LinkStatus.ServeWarning(link, Now, Central));
    }

    [Fact]
    public void An_expired_link_with_an_expired_url_redirects()
    {
        LinkResponse link = LinkTestSupport.Link(json =>
        {
            json["expires_at"] = "2026-11-30T23:00:00+00:00";
            json["expired_url"] = "https://shop.example.com/over";
        });

        Assert.Equal(
            "The link expired at 2026-12-01 00:00; the edge now redirects to https://shop.example.com/over.",
            LinkStatus.ServeWarning(link, Now, Central));
    }

    [Fact]
    public void A_switched_off_domain_warns_and_an_active_or_unknown_one_does_not()
    {
        DomainResponse active = Domain(isActive: true);
        DomainResponse inactive = Domain(isActive: false);

        Assert.Null(LinkStatus.DomainWarning(null));
        Assert.Null(LinkStatus.DomainWarning(active));
        Assert.Equal(
            "The domain go.example.com is switched off, so the edge answers 404 for this link.",
            LinkStatus.DomainWarning(inactive));
    }

    [Fact]
    public void A_domain_waiting_for_its_dns_record_names_the_verify_command()
    {
        DomainResponse waiting = WorkspaceFixtures.Read<DomainResponse>(WorkspaceFixtures.PendingDomainObject());

        Assert.Equal(
            "The domain go.example.com is waiting for its DNS TXT record, so the edge answers 404 for this link until"
                + " `kyberware domains verify go.example.com` succeeds.",
            LinkStatus.DomainWarning(waiting));
    }

    [Fact]
    public void An_active_domain_whose_ownership_is_not_verified_has_no_warning()
    {
        DomainResponse active = WorkspaceFixtures.Read<DomainResponse>(WorkspaceFixtures.PendingDomainObject(isActive: true));

        Assert.Null(LinkStatus.DomainWarning(active));
    }

    [Fact]
    public void A_verified_domain_that_was_switched_off_gets_the_switched_off_warning()
    {
        DomainResponse off = WorkspaceFixtures.Read<DomainResponse>(WorkspaceFixtures.VerifiedDomainObject(isActive: false));

        Assert.Equal(
            "The domain go.example.com is switched off, so the edge answers 404 for this link.",
            LinkStatus.DomainWarning(off));
    }

    private static DomainResponse Domain(bool isActive) =>
        new()
        {
            Id = Guid.Parse(LinkFixtures.DomainId),
            TenantId = Guid.Parse(LinkFixtures.TenantId),
            Host = LinkFixtures.LinkHost,
            IsDefault = true,
            IsActive = isActive,
            TlsStatus = "ok",
            AasaStatus = "ok",
            AssetlinksStatus = "ok",
            CreatedAt = Now,
        };
}
