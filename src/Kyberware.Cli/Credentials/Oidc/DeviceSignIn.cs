using System.Globalization;
using System.Text.Json;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>The device sign-in (RFC 8628): the user enters a code on another device while the CLI polls the token endpoint.</summary>
internal static class DeviceSignIn
{
    /// <summary>The validity of a device code when the identity provider names none, in seconds.</summary>
    private const long DefaultExpiresIn = 600;

    /// <summary>The wait between two polls when the identity provider names none, in seconds.</summary>
    private const long DefaultInterval = 5;

    /// <summary>The shortest wait between two polls, in seconds.</summary>
    private const long MinInterval = 1;

    /// <summary>The longest wait between two polls, in seconds.</summary>
    private const long MaxInterval = 60;

    /// <summary>How much longer every poll waits after a <c>slow_down</c>, in seconds.</summary>
    private const long SlowDownStep = 5;

    /// <summary>
    /// Runs the sign-in: asks for a device code, shows the address and the code, and polls until the user finished,
    /// refused, or the code expired. No browser is opened.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="steps">The writer of the steps.</param>
    /// <param name="http">The sender of identity provider requests.</param>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <param name="discovery">The discovery document, with a device authorization endpoint.</param>
    /// <param name="scopes">The scopes to ask for.</param>
    /// <param name="cancellationToken">Ctrl+C.</param>
    /// <returns>The checked tokens.</returns>
    /// <exception cref="CliException">The sign-in failed; every failure of the oidc spec §1.5 and §1.6.</exception>
    public static async Task<OidcTokens> RunAsync(
        CliContext context,
        IOutputWriter steps,
        OidcHttp http,
        ServerSignIn server,
        OidcDiscovery discovery,
        IReadOnlyList<string> scopes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(scopes);

        Uri endpoint = discovery.DeviceAuthorizationEndpoint
            ?? throw new InvalidOperationException("The identity provider names no device authorization endpoint.");
        string clientId = OidcText.Shown(server.ClientId);

        OidcFormAnswer authorization = await http.PostFormAsync(
            endpoint,
            [
                new KeyValuePair<string, string>("client_id", server.ClientId),
                new KeyValuePair<string, string>("scope", string.Join(' ', scopes)),
                new KeyValuePair<string, string>("audience", server.Audience),
            ],
            cancellationToken);
        if (!authorization.IsSuccess)
        {
            throw authorization.Error is "unauthorized_client" or OidcFormAnswer.InvalidClient
                ? new CliException(
                    "The identity provider does not let client " + clientId + " sign in with a code on another device.",
                    ExitCodes.InvalidData,
                    "Ask the identity provider's administrator to allow the device authorization grant for this client, or sign in"
                        + " in a browser with `kyberware login --sso`.")
                : TokenErrors.ForExchange(authorization, server, SignInMethod.Device, scopes);
        }

        JsonElement body = authorization.Body ?? default;
        string? deviceCode = OidcJson.String(body, "device_code");
        string? userCode = OidcJson.String(body, "user_code");
        if (string.IsNullOrEmpty(deviceCode) || string.IsNullOrEmpty(userCode))
        {
            throw new CliException(
                "The identity provider's answer carries no device code.",
                ExitCodes.InvalidData,
                OidcText.RunDeviceLoginAgainHint);
        }

        string? verificationText = OidcJson.String(body, "verification_uri") ?? OidcJson.String(body, "verification_url");
        if (verificationText is null || !OidcDiscovery.IsValidEndpoint(verificationText, server.Authority, out Uri? verification))
        {
            throw OidcDiscovery.InvalidEndpoint(OidcText.Shown(server.Authority.OriginalString), verificationText);
        }

        Uri? complete = OidcJson.String(body, "verification_uri_complete") is { } completeText
            && OidcDiscovery.IsValidEndpoint(completeText, server.Authority, out Uri? completeUri)
            ? completeUri
            : null;

        long expiresIn = OidcJson.Number(body, "expires_in") is long given and > 0 ? given : DefaultExpiresIn;
        long interval = Math.Clamp(OidcJson.Number(body, "interval") ?? DefaultInterval, MinInterval, MaxInterval);
        long limit = Math.Min(expiresIn, (long)OidcConstants.DeviceTimeoutCap.TotalSeconds);
        long minutes = (limit + 59) / 60;

        steps.Info(
            "On any device, open the address below and enter the code. The code expires in "
            + minutes.ToString(CultureInfo.InvariantCulture) + (minutes == 1 ? " minute." : " minutes."));
        List<(string Label, string Value)> rows = [("Address", verification.AbsoluteUri), ("Code", userCode)];
        if (complete is not null)
        {
            rows.Add(("Or open", complete.AbsoluteUri));
        }

        steps.WriteCopyable(null, rows);
        steps.Info("Waiting for the sign-in. Press Ctrl+C to stop.");

        long waited = 0;
        while (true)
        {
            await context.Delay(TimeSpan.FromSeconds(interval), cancellationToken);
            waited += interval;

            OidcFormAnswer answer = await http.PostFormAsync(
                discovery.TokenEndpoint,
                [
                    new KeyValuePair<string, string>("grant_type", OidcConstants.DeviceCodeGrant),
                    new KeyValuePair<string, string>("device_code", deviceCode),
                    new KeyValuePair<string, string>("client_id", server.ClientId),
                ],
                cancellationToken);
            if (answer.IsSuccess)
            {
                OidcTokens tokens = OidcTokens.Read(answer, context.Now, server, previousRefreshToken: null);
                if (tokens.IdToken is { } idToken)
                {
                    _ = IdTokenCheck.Verify(idToken, discovery.Issuer, server.ClientId, nonce: null);
                }

                return tokens;
            }

            switch (answer.Error)
            {
                case "authorization_pending":
                    break;
                case "slow_down":
                    interval = Math.Min(interval + SlowDownStep, MaxInterval);
                    break;
                case OidcText.AccessDeniedError:
                    throw new CliException(OidcText.AccessDenied, ExitCodes.Unauthorized, OidcText.AccessDeniedHint);
                case "expired_token":
                    throw Expired();
                default:
                    throw TokenErrors.ForExchange(answer, server, SignInMethod.Device, scopes);
            }

            if (waited >= limit)
            {
                throw Expired();
            }
        }
    }

    /// <summary>The failure for a code that expired before the user finished.</summary>
    /// <returns>The exception (exit code <see cref="ExitCodes.ServerError"/>).</returns>
    private static CliException Expired() =>
        new("The code expired before the sign-in was completed.", ExitCodes.ServerError, OidcText.RunDeviceLoginAgainHint);
}
