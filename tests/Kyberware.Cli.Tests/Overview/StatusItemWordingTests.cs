using Kyberware.Cli.Commands;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Overview;

namespace Kyberware.Cli.Tests.Overview;

public sealed class StatusItemWordingTests
{
    public static TheoryData<string, string> TokenWordings =>
        new()
        {
            { AuthCommands.NotVisible, StatusItemWording.NotVisibleToSignIn },
            { HealthChecks.LinksReadText, StatusItemWording.NotVisibleToSignIn },
            { HealthChecks.KeysReadText, StatusItemWording.RoleMayNotSeeThem },
        };

    [Fact]
    public void The_texts_are_those_of_token_sessions()
    {
        Assert.Equal("not visible to this sign-in", StatusItemWording.NotVisibleToSignIn);
        Assert.Equal("your role may not see them (needs the admin or owner role)", StatusItemWording.RoleMayNotSeeThem);
    }

    [Theory]
    [MemberData(nameof(TokenWordings))]
    public void A_token_session_is_told_about_the_sign_in_and_the_role(string summary, string expected)
    {
        StatusItem item = Item(summary);

        StatusItem worded = StatusItemWording.ForCredential(item, CredentialKind.Token);

        Assert.Equal(expected, worded.Summary);
        Assert.Equal(item with { Summary = expected }, worded);
    }

    [Theory]
    [MemberData(nameof(TokenWordings))]
    public void The_optional_prefix_is_kept(string summary, string expected)
    {
        StatusItem item = Item(StatusItem.OptionalPrefix + summary, optional: true);

        StatusItem worded = StatusItemWording.ForCredential(item, CredentialKind.Token);

        Assert.Equal(StatusItem.OptionalPrefix + expected, worded.Summary);
        Assert.True(worded.Optional);
    }

    [Theory]
    [InlineData(AuthCommands.NotVisible)]
    [InlineData(HealthChecks.LinksReadText)]
    [InlineData(HealthChecks.KeysReadText)]
    public void Api_key_sessions_and_sessions_without_a_credential_keep_the_item(string summary)
    {
        StatusItem item = Item(summary);

        Assert.Same(item, StatusItemWording.ForCredential(item, CredentialKind.ApiKey));
        Assert.Same(item, StatusItemWording.ForCredential(item, CredentialKind.None));
    }

    [Theory]
    [InlineData("3 active, 1 expires soon")]
    [InlineData(StatusItem.NotReportedText)]
    [InlineData("could not be read: The Kyberware server failed while handling the request.")]
    [InlineData(StatusItem.OptionalPrefix + "after the app")]
    [InlineData("not visible to this key, really")]
    public void Other_texts_stay_as_they_are(string summary)
    {
        StatusItem item = Item(summary);

        Assert.Same(item, StatusItemWording.ForCredential(item, CredentialKind.Token));
    }

    private static StatusItem Item(string summary, bool optional = false) =>
        new()
        {
            Id = "api_keys",
            Label = "API keys",
            State = StatusState.NotVisible,
            Summary = summary,
            Next = "kyberware keys list",
            Optional = optional,
        };
}
