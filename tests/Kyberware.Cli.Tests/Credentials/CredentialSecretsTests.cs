using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Tests.Credentials;

public sealed class CredentialSecretsTests
{
    private const string Secret = "kyberware_AbCd1234_test-only-not-a-real-secret-0000000000000000";

    [Fact]
    public void A_normal_key_is_valid_and_printable_ascii()
    {
        CredentialSecrets.EnsureValid(Secret);

        Assert.True(CredentialSecrets.IsPrintableAscii(Secret));
    }

    [Fact]
    public void Non_ascii_is_not_printable_ascii()
    {
        Assert.False(CredentialSecrets.IsPrintableAscii("café"));
        Assert.False(CredentialSecrets.IsPrintableAscii("tab\there"));
    }

    [Fact]
    public void A_credential_of_2048_characters_is_valid()
    {
        Assert.Equal(2048, CredentialSecrets.MaxLength);

        CredentialSecrets.EnsureValid(new string('a', 2048));
    }

    [Fact]
    public void A_credential_longer_than_the_limit_is_refused()
    {
        string tooLong = new('a', CredentialSecrets.MaxLength + 1);

        CliException error = Assert.Throws<CliException>(() => CredentialSecrets.EnsureValid(tooLong));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.DoesNotContain(tooLong, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_removes_every_occurrence()
    {
        string text = "failed for " + Secret + " and again " + Secret;

        string redacted = CredentialSecrets.Redact(text, Secret);

        Assert.DoesNotContain(Secret, redacted, StringComparison.Ordinal);
        Assert.Equal("failed for [redacted] and again [redacted]", redacted);
    }

    [Fact]
    public void Process_result_ToString_and_summary_never_show_the_secret()
    {
        CredentialProcessResult result = new(1, Secret + "\n", "\n  error: could not store " + Secret + "\nsecond line\n");

        Assert.Equal("exit code 1", result.ToString());
        Assert.Equal("error: could not store [redacted]", result.ErrorSummary(Secret));
    }

    [Fact]
    public void Process_result_summary_falls_back_to_the_exit_code()
    {
        CredentialProcessResult result = new(44, "", "");

        Assert.Equal("exit code 44", result.ErrorSummary(null));
    }

    [Fact]
    public void Process_result_summary_is_shortened()
    {
        CredentialProcessResult result = new(1, "", new string('x', 500));

        string summary = result.ErrorSummary(null);

        Assert.Equal(203, summary.Length);
        Assert.EndsWith("...", summary, StringComparison.Ordinal);
    }
}
