using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Configuration;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Infrastructure;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class OidcTokenSourceTests
{
    private static readonly DateTimeOffset Now = FixedTimeProvider.DefaultNow;

    private static readonly string OldAccess = OidcFixtures.AccessToken(subject: "old");

    private static readonly string NewAccess = OidcFixtures.AccessToken(subject: "new");

    [Fact]
    public async Task A_fresh_token_is_handed_out_without_a_request()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddMinutes(10));

        string token = await rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken);

        SecretAssert.Same(OldAccess, token);
        Assert.Empty(rig.Requests);
        Assert.Empty(rig.Verbose);
        Assert.Empty(rig.Notices);
    }

    [Fact]
    public async Task A_token_without_a_known_expiry_is_handed_out_until_the_server_refuses_it()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, null);

        SecretAssert.Same(OldAccess, await rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));
        Assert.Empty(rig.Requests);
    }

    [Fact]
    public async Task A_token_that_expires_within_60_seconds_is_renewed_with_one_refresh_and_the_rotated_tokens_are_stored()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(59));
        rig.Answer(() => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(NewAccess, OidcFixtures.RotatedRefreshToken)));

        string token = await rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken);

        SecretAssert.Same(NewAccess, token);
        CapturedRequest refresh = Assert.Single(rig.Requests);
        Assert.Equal(HttpMethod.Post, refresh.Method);
        Assert.Equal(OidcFixtures.TokenEndpoint, refresh.Uri.AbsoluteUri);
        Assert.Equal(["grant_type", "refresh_token", "client_id"], OidcFixtures.FormNames(refresh.Body));
        Dictionary<string, string> form = OidcFixtures.Form(refresh.Body);
        Assert.Equal("refresh_token", form["grant_type"]);
        SecretAssert.Same(OidcFixtures.RefreshToken, form["refresh_token"]);
        Assert.Equal(OidcFixtures.ClientId, form["client_id"]);
        Assert.False(refresh.Headers.ContainsKey("Authorization"));

        OidcSession stored = (await rig.Sessions.ReadAsync(TestContext.Current.CancellationToken)).Session!;
        Assert.Equal(OidcFixtures.SessionId, stored.SessionId);
        SecretAssert.Same(NewAccess, stored.AccessToken);
        SecretAssert.Same(OidcFixtures.RotatedRefreshToken, stored.RefreshToken!);
        Assert.Equal(Now.AddSeconds(300), stored.ExpiresAt);

        string line = Assert.Single(rig.Verbose);
        Assert.StartsWith("POST login.example.com/realms/kyberware/protocol/openid-connect/token → 200", line, StringComparison.Ordinal);
        Assert.Empty(rig.Notices);
        rig.AssertNoTokenInLines(OldAccess, NewAccess, OidcFixtures.RefreshToken, OidcFixtures.RotatedRefreshToken);
    }

    [Fact]
    public async Task Twenty_concurrent_requests_share_one_renewal()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(30));
        rig.Answer(() => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(NewAccess)));
        OidcTokenSource source = rig.Source();

        string[] tokens = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => source.GetAsync(rig.Log, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)));

        Assert.All(tokens, token => SecretAssert.Same(NewAccess, token));
        Assert.Single(rig.Requests);
    }

    [Fact]
    public async Task A_rejected_old_token_gets_the_current_one_without_a_request()
    {
        using Rig rig = new();
        await rig.SeedAsync(NewAccess, OidcFixtures.RefreshToken, Now.AddMinutes(10));
        OidcTokenSource source = rig.Source();
        _ = await source.GetAsync(rig.Log, TestContext.Current.CancellationToken);

        string? token = await source.RenewAsync(OldAccess, rig.Log, TestContext.Current.CancellationToken);

        SecretAssert.Same(NewAccess, token!);
        Assert.Empty(rig.Requests);
    }

    [Fact]
    public async Task A_rejected_current_token_is_renewed_even_when_it_has_not_expired()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddMinutes(10));
        rig.Answer(() => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(NewAccess)));
        OidcTokenSource source = rig.Source();
        _ = await source.GetAsync(rig.Log, TestContext.Current.CancellationToken);

        string? token = await source.RenewAsync(OldAccess, rig.Log, TestContext.Current.CancellationToken);

        SecretAssert.Same(NewAccess, token!);
        Assert.Single(rig.Requests);
        SecretAssert.Same(OidcFixtures.RefreshToken, (await rig.Sessions.ReadAsync(TestContext.Current.CancellationToken)).Session!.RefreshToken!);
    }

    [Theory]
    [InlineData("invalid_grant", HttpStatusCode.BadRequest)]
    [InlineData("invalid_client", HttpStatusCode.Unauthorized)]
    [InlineData("unauthorized_client", HttpStatusCode.BadRequest)]
    [InlineData("invalid_request", HttpStatusCode.BadRequest)]
    public async Task A_refresh_the_identity_provider_refuses_ends_the_sign_in(string error, HttpStatusCode status)
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(-5));
        rig.Answer(() => OidcFixtures.ErrorAnswer(error, status));

        CliException ended = await Assert.ThrowsAsync<CliException>(() => rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));
        string? renewed = await rig.Source().RenewAsync(OldAccess, rig.Log, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, ended.ExitCode);
        Assert.Equal("The identity provider ended the sign-in of profile default.", ended.Message);
        Assert.Equal("Sign in again with `kyberware login`.", ended.Hint);
        Assert.Null(renewed);
    }

    [Fact]
    public async Task An_identity_provider_that_cannot_be_reached_leaves_a_still_valid_token_in_use_with_a_verbose_line()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(30));
        rig.Answer(() => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"));

        string token = await rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken);

        SecretAssert.Same(OldAccess, token);
        Assert.Equal(2, rig.Verbose.Count);
        Assert.Equal(
            "The identity provider could not be reached; the current sign-in token is still valid until "
                + DisplayFormat.Timestamp(Now.AddSeconds(30), TimeZoneInfo.Utc) + ".",
            rig.Verbose[1]);
        Assert.Empty(rig.Notices);
    }

    [Fact]
    public async Task An_identity_provider_that_cannot_be_reached_after_the_expiry_is_exit_1()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(-1));
        rig.Answer(() => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"));

        CliException error = await Assert.ThrowsAsync<CliException>(() => rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));
        CliException renewal = await Assert.ThrowsAsync<CliException>(
            () => rig.Source().RenewAsync(OldAccess, rig.Log, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.StartsWith("Cannot reach the identity provider at login.example.com: ", error.Message, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.ServerError, renewal.ExitCode);
    }

    [Fact]
    public async Task An_expired_sign_in_without_a_refresh_token_has_ended()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, null, Now.AddMinutes(-3));

        CliException error = await Assert.ThrowsAsync<CliException>(() => rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));
        string? renewed = await rig.Source().RenewAsync(OldAccess, rig.Log, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "The sign-in of profile default ended at " + DisplayFormat.Timestamp(Now.AddMinutes(-3), TimeZoneInfo.Utc) + ".",
            error.Message);
        Assert.Equal("Sign in again with `kyberware login`.", error.Hint);
        Assert.Null(renewed);
        Assert.Empty(rig.Requests);
    }

    [Fact]
    public async Task A_token_still_valid_without_a_refresh_token_is_handed_out_until_it_expires()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, null, Now.AddSeconds(20));

        SecretAssert.Same(OldAccess, await rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));
        Assert.Empty(rig.Requests);
    }

    [Fact]
    public async Task A_renewal_that_cannot_be_stored_is_a_note_and_the_new_token_is_used()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(10));
        rig.Answer(() => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(NewAccess)));
        rig.Store.FailSaves = true;

        string token = await rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken);

        SecretAssert.Same(NewAccess, token);
        Assert.Equal(
            [
                "The renewed sign-in of profile default could not be stored, so the next command may ask you to sign in again. "
                    + FailingSaveStore.FailureMessage,
            ],
            rig.Notices);
        rig.AssertNoTokenInLines(OldAccess, NewAccess, OidcFixtures.RefreshToken);
    }

    [Fact]
    public async Task A_renewal_too_long_to_store_is_a_note_and_the_new_token_is_used()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(10));
        string huge = OidcFixtures.Jwt(new JsonObject { ["aud"] = OidcFixtures.Audience, ["pad"] = new string('p', OidcConstants.MaxTokenCharacters) });
        rig.Answer(() => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(huge)));

        string token = await rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken);

        SecretAssert.Same(huge, token);
        Assert.Equal(
            ["The renewed sign-in of profile default is too long to store, so the next command will ask you to sign in again."],
            rig.Notices);
        SecretAssert.Same(OldAccess, (await rig.Sessions.ReadAsync(TestContext.Current.CancellationToken)).Session!.AccessToken);
    }

    [Fact]
    public async Task A_token_another_command_renewed_meanwhile_is_adopted_without_a_request()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddMinutes(10));
        OidcTokenSource source = rig.Source();
        _ = await source.GetAsync(rig.Log, TestContext.Current.CancellationToken);
        await rig.Sessions.WriteAsync(
            new OidcSession(OidcFixtures.SessionId, NewAccess, OidcFixtures.RotatedRefreshToken, Now.AddMinutes(20)),
            TestContext.Current.CancellationToken);
        rig.Clock.Now = Now.AddMinutes(9.5);

        string token = await source.GetAsync(rig.Log, TestContext.Current.CancellationToken);

        SecretAssert.Same(NewAccess, token);
        Assert.Empty(rig.Requests);
    }

    [Fact]
    public async Task A_stored_session_that_is_not_the_recorded_one_is_not_used()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddMinutes(10), sessionId: "fedcba9876543210");

        CliException error = await Assert.ThrowsAsync<CliException>(() => rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "The stored sign-in of profile default is not the one recorded for https://go.example.test, so it is not used.",
            error.Message);
        Assert.Equal("Sign in again with `kyberware login`.", error.Hint);
    }

    [Fact]
    public async Task Entries_that_stay_unreadable_after_a_second_read_under_the_lock_cannot_be_read()
    {
        using Rig rig = new();
        await rig.Store.SaveAsync("default.oidc", "kyberware-oidc 1 " + OidcFixtures.SessionId + " 0000abcd 1 6 0 0", TestContext.Current.CancellationToken);

        CliException error = await Assert.ThrowsAsync<CliException>(() => rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));

        Assert.Equal("The stored sign-in of profile default cannot be read.", error.Message);
        Assert.True(File.Exists(Path.Combine(rig.ConfigDirectory, "locks", "default.oidc.lock")));
    }

    [Fact]
    public async Task No_stored_session_or_a_signed_out_profile_is_not_signed_in()
    {
        using Rig rig = new();

        CliException empty = await Assert.ThrowsAsync<CliException>(() => rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));
        CliException signedOut = await Assert.ThrowsAsync<CliException>(() => rig.Source(
            settings: Profile(OidcFixtures.Settings(sessionId: null)),
            profile: "acme").GetAsync(rig.Log, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, empty.ExitCode);
        Assert.Equal("You are not signed in: there is no stored sign-in.", empty.Message);
        Assert.Equal("Sign in with `kyberware login`.", empty.Hint);
        Assert.Equal("You are not signed in with profile acme: there is no stored sign-in.", signedOut.Message);
        Assert.Equal("Sign in with `kyberware login --profile acme`.", signedOut.Hint);
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("client_id")]
    [InlineData("token_endpoint")]
    public async Task Incomplete_settings_ask_for_a_new_sign_in(string missing)
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddMinutes(10));
        OidcSettings settings = missing switch
        {
            "issuer" => OidcFixtures.Settings() with { Issuer = null },
            "client_id" => OidcFixtures.Settings() with { ClientId = " " },
            _ => OidcFixtures.Settings() with { TokenEndpoint = "not an address" },
        };

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => rig.Source(settings: Profile(settings)).GetAsync(rig.Log, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("The sign-in settings of profile default are incomplete.", error.Message);
        Assert.Equal("Sign in again with `kyberware login`.", error.Hint);
        Assert.Empty(rig.Requests);
    }

    [Fact]
    public async Task A_keyring_out_of_reach_is_named()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddMinutes(10));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => rig.Source(keyringUnreachable: true).GetAsync(rig.Log, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "The sign-in of profile default is in the operating system keyring, which is not available in this session.",
            error.Message);
        Assert.Equal(
            "Run the command where the keyring is available, for example in a desktop session, or set KYBERWARE_API_KEY.",
            error.Hint);
    }

    [Fact]
    public async Task A_renewal_uses_no_token_for_another_audience_than_the_recorded_one()
    {
        using Rig rig = new();
        await new OidcSessionStore(rig.Store, "staging").WriteAsync(
            new OidcSession(OidcFixtures.SessionId, OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(59)),
            TestContext.Current.CancellationToken);
        rig.Answer(() => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(audience: "other-api"))));

        CliException refused = await Assert.ThrowsAsync<CliException>(
            () => rig.Source(profile: "staging").GetAsync(rig.Log, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, refused.ExitCode);
        Assert.Equal(
            "The identity provider issued a token for other-api, but the recorded sign-in is for " + OidcFixtures.Audience
                + ". The CLI client did not use this token.",
            refused.Message);
        Assert.Equal("Sign in again with `kyberware login --profile staging`.", refused.Hint);
    }

    [Fact]
    public async Task A_renewal_whose_answer_fails_the_token_checks_is_exit_5()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(-1));
        rig.Answer(() => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer("opaque-token")));

        CliException error = await Assert.ThrowsAsync<CliException>(() => rig.Source().GetAsync(rig.Log, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Contains("not a signed JWT", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_log_nothing_is_written_anywhere()
    {
        using Rig rig = new();
        await rig.SeedAsync(OldAccess, OidcFixtures.RefreshToken, Now.AddSeconds(10));
        rig.Answer(() => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(NewAccess)));
        rig.Store.FailSaves = true;

        string token = await rig.Source().GetAsync(TokenSourceLog.None, TestContext.Current.CancellationToken);

        SecretAssert.Same(NewAccess, token);
        Assert.Empty(rig.Verbose);
        Assert.Empty(rig.Notices);
    }

    [Fact]
    public async Task The_session_is_described_from_memory_after_the_first_token()
    {
        using Rig rig = new();
        await rig.SeedAsync(OidcFixtures.AccessToken(role: "admin"), OidcFixtures.RefreshToken, Now.AddMinutes(10));
        OidcTokenSource source = rig.Source();

        OidcSessionView? before = await source.DescribeAsync(TestContext.Current.CancellationToken);
        _ = await source.GetAsync(rig.Log, TestContext.Current.CancellationToken);
        OidcSessionView? after = await source.DescribeAsync(TestContext.Current.CancellationToken);

        Assert.Null(before);
        Assert.Equal(new OidcSessionView(OidcFixtures.Account, OidcFixtures.Authority, "admin", Now.AddMinutes(10), Renews: true), after);
    }

    private static ProfileSettings Profile(OidcSettings settings) =>
        new() { Server = CliHarness.Server, SignIn = ProfileSettings.OidcSignIn, Oidc = settings };

    /// <summary>A token source over an in-memory store, a fake identity provider, a fixed clock and recorded lines.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly ScratchDirectory _scratch = new();
        private readonly FakeHttpMessageHandler _handler;
        private readonly HttpClient _http;
        private Func<HttpResponseMessage> _answer = () => throw new InvalidOperationException("The identity provider was not asked for.");

        public Rig()
        {
            _handler = new FakeHttpMessageHandler(_ => _answer());
            _http = new HttpClient(_handler, disposeHandler: false);
            Log = new TokenSourceLog(line => { lock (Verbose) { Verbose.Add(line); } }, line => { lock (Notices) { Notices.Add(line); } });
        }

        public FailingSaveStore Store { get; } = new();

        public FixedTimeProvider Clock { get; } = new();

        public List<string> Verbose { get; } = [];

        public List<string> Notices { get; } = [];

        public List<TimeSpan> Delays { get; } = [];

        public TokenSourceLog Log { get; }

        public string ConfigDirectory => _scratch.ConfigDirectory;

        public List<CapturedRequest> Requests => _handler.Requests;

        public OidcSessionStore Sessions => new(Store, "default");

        public void Answer(Func<HttpResponseMessage> answer) => _answer = answer;

        public Task SeedAsync(string access, string? refresh, DateTimeOffset? expiresAt, string sessionId = OidcFixtures.SessionId) =>
            Sessions.WriteAsync(new OidcSession(sessionId, access, refresh, expiresAt), TestContext.Current.CancellationToken);

        public OidcTokenSource Source(ProfileSettings? settings = null, bool keyringUnreachable = false, string profile = "default") =>
            new(
                new OidcSessionStore(Store, profile),
                profile,
                settings ?? Profile(OidcFixtures.Settings()),
                keyringUnreachable,
                _http,
                Clock,
                (wait, _) =>
                {
                    lock (Delays)
                    {
                        Delays.Add(wait);
                    }

                    return Task.CompletedTask;
                },
                ConfigDirectory);

        public void AssertNoTokenInLines(params string[] tokens)
        {
            foreach (string token in tokens)
            {
                bool shown = Verbose.Concat(Notices).Any(line => line.Contains(token, StringComparison.Ordinal));
                Assert.False(shown, "A token shows up in a line of the token source.");
            }
        }

        public void Dispose()
        {
            _http.Dispose();
            _handler.Dispose();
            _scratch.Dispose();
        }
    }

    /// <summary>An in-memory store whose saves fail while <see cref="FailSaves"/> is set.</summary>
    private sealed class FailingSaveStore : ICredentialStore
    {
        public const string FailureMessage = "The test keyring could not store the credential: it is locked.";

        private readonly InMemoryCredentialStore _inner = new();

        public bool FailSaves { get; set; }

        public string Name => "Test keyring";

        public Task SaveAsync(string profile, string secret, CancellationToken cancellationToken) =>
            FailSaves
                ? throw new CliException(FailureMessage, ExitCodes.ServerError, "Unlock the test keyring.")
                : _inner.SaveAsync(profile, secret, cancellationToken);

        public Task<string?> ReadAsync(string profile, CancellationToken cancellationToken) => _inner.ReadAsync(profile, cancellationToken);

        public Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken) => _inner.DeleteAsync(profile, cancellationToken);
    }
}
