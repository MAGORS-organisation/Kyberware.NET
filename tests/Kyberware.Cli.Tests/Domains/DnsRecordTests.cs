using System.Text.Json;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Domains;

public sealed class DnsRecordTests
{
    [Fact]
    public void A_record_in_the_Kyberware_form_is_shown()
    {
        DomainResponse domain = DomainTestData.Read<DomainResponse>(DomainTestData.PendingObject());

        DnsRecord? record = DnsRecord.For(domain);

        Assert.Equal(new DnsRecord(DomainTestData.TxtHost, "TXT", DomainTestData.TxtValue), record);
        Assert.False(DnsRecord.IsUntrusted(domain));
        Assert.Equal(
            [("Name", DomainTestData.TxtHost), ("Type", "TXT"), ("Value", DomainTestData.TxtValue)],
            record!.Rows());
    }

    [Fact]
    public void The_record_name_is_compared_ignoring_case_and_shown_in_the_host_spelling()
    {
        DomainResponse domain = DomainTestData.Read<DomainResponse>(
            DomainTestData.PendingObject(txtHost: "_KYBERWARE-VERIFY.Go.Example.COM"));

        Assert.Equal(DomainTestData.TxtHost, DnsRecord.For(domain)?.Name);
    }

    [Fact]
    public void An_active_domain_waiting_for_its_record_gets_it_too()
    {
        DomainResponse domain = DomainTestData.Read<DomainResponse>(DomainTestData.PendingObject(isActive: true));

        Assert.NotNull(DnsRecord.For(domain));
    }

    [Theory]
    [InlineData("_kyberware-verify.links.example.org", DomainTestData.TxtValue)]
    [InlineData("_acme-challenge.go.example.com", DomainTestData.TxtValue)]
    [InlineData("go.example.com", DomainTestData.TxtValue)]
    [InlineData("_kyberware-verify.go.example.com.evil.example", DomainTestData.TxtValue)]
    [InlineData("", DomainTestData.TxtValue)]
    [InlineData(DomainTestData.TxtHost, "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3J")]
    [InlineData(DomainTestData.TxtHost, "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3JhX")]
    [InlineData(DomainTestData.TxtHost, "google-site-verification=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh")]
    [InlineData(DomainTestData.TxtHost, "KYBERWARE-VERIFY=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh")]
    [InlineData(DomainTestData.TxtHost, "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdl+3Jh")]
    [InlineData(DomainTestData.TxtHost, "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdl/3Jh")]
    [InlineData(DomainTestData.TxtHost, "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3J=")]
    [InlineData(DomainTestData.TxtHost, " kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh")]
    [InlineData(DomainTestData.TxtHost, "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh\n")]
    [InlineData(DomainTestData.TxtHost, "v=spf1 include:example.com ~all")]
    public void A_record_in_any_other_form_is_not_shown(string name, string value)
    {
        DomainResponse domain = DomainTestData.Read<DomainResponse>(DomainTestData.PendingObject(txtHost: name, txtValue: value));

        Assert.Null(DnsRecord.For(domain));
        Assert.True(DnsRecord.IsUntrusted(domain));
    }

    /// <summary>A server cannot make the CLI show any other DNS record, also not in the answer to a refused request.</summary>
    [Theory]
    [InlineData(DomainTestData.TxtHost, DomainTestData.TxtValue, true)]
    [InlineData("_KYBERWARE-VERIFY.Go.Example.COM", DomainTestData.TxtValue, true)]
    [InlineData("_kyberware-verify.links.example.org", DomainTestData.TxtValue, false)]
    [InlineData("_acme-challenge.go.example.com", DomainTestData.TxtValue, false)]
    [InlineData(DomainTestData.TxtHost, "google-site-verification=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh", false)]
    [InlineData(DomainTestData.TxtHost, "kyberware-verify=Zm9vYmFyYmF6cXV4cXV1eGNvcmdlZ3Jh\nv=spf1", false)]
    [InlineData(null, DomainTestData.TxtValue, false)]
    [InlineData(DomainTestData.TxtHost, null, false)]
    [InlineData(null, null, false)]
    public void Read_takes_a_record_only_in_the_Kyberware_form_for_this_host(string? name, string? value, bool taken)
    {
        DnsRecord? record = DnsRecord.Read(LinkFixtures.LinkHost, name, value);

        Assert.Equal(taken ? new DnsRecord(DomainTestData.TxtHost, "TXT", DomainTestData.TxtValue) : null, record);
    }

    [Fact]
    public void A_pending_domain_without_a_value_is_untrusted()
    {
        DomainResponse domain = DomainTestData.Read<DomainResponse>(DomainTestData.PendingObject(txtValue: null));

        Assert.Null(DnsRecord.For(domain));
        Assert.True(DnsRecord.IsUntrusted(domain));
    }

    [Fact]
    public void A_verified_domain_or_one_that_needs_no_record_has_none()
    {
        DomainResponse verified = DomainTestData.Read<DomainResponse>(DomainTestData.VerifiedObject());
        DomainResponse notRequired = DomainTestData.Domain();

        Assert.Null(DnsRecord.For(verified));
        Assert.False(DnsRecord.IsUntrusted(verified));
        Assert.Null(DnsRecord.For(notRequired));
        Assert.False(DnsRecord.IsUntrusted(notRequired));
    }

    [Fact]
    public void An_untrusted_record_is_a_server_error_with_a_hint()
    {
        CliException error = DnsRecord.Untrusted();

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("The server sent a DNS ownership record that is not in the Kyberware form, so it is not shown.", error.Message);
        Assert.Equal(
            "Do not publish DNS records the CLI did not show; check with `kyberware whoami` that this is your server.",
            error.Hint);
    }

    [Fact]
    public void The_record_serializes_as_name_type_and_value()
    {
        DnsRecord record = new(DomainTestData.TxtHost, DnsRecord.TxtType, DomainTestData.TxtValue);

        string json = JsonSerializer.Serialize(record, KyberwareJson.Default);

        Assert.Equal(
            "{\"name\":\"" + DomainTestData.TxtHost + "\",\"type\":\"TXT\",\"value\":\"" + DomainTestData.TxtValue + "\"}",
            json);
    }
}
