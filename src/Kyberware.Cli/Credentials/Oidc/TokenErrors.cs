using System.Globalization;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>The failures for an error answer of the token endpoint (RFC 6749 §5.2, RFC 8628 §3.5) at sign-in.</summary>
internal static class TokenErrors
{
    /// <summary>The failure for an error answer of a code or device exchange.</summary>
    /// <param name="answer">The error answer.</param>
    /// <param name="server">The server's single sign-on settings: the client id.</param>
    /// <param name="method">How the sign-in runs, which words the hints.</param>
    /// <param name="scopes">The scopes the sign-in asked for.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.InvalidData"/>).</returns>
    public static CliException ForExchange(OidcFormAnswer answer, ServerSignIn server, SignInMethod method, IReadOnlyList<string> scopes)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(scopes);

        string clientId = OidcText.Shown(server.ClientId);
        string error = answer.Error ?? "HTTP " + answer.Status.ToString(CultureInfo.InvariantCulture);
        return error switch
        {
            "invalid_grant" => new CliException(
                "The identity provider refused the sign-in code (invalid_grant).",
                ExitCodes.InvalidData,
                "Run `kyberware login" + (method == SignInMethod.Device ? " --device" : string.Empty)
                    + "` again and finish soon: a sign-in code works only once and only briefly."),
            OidcFormAnswer.InvalidClient => new CliException(
                "The identity provider refused client " + clientId + " (invalid_client).",
                ExitCodes.InvalidData,
                "Ask the identity provider's administrator to make client " + clientId + " a public client without a client secret."),
            "unauthorized_client" => new CliException(
                "The identity provider does not let client " + clientId + " use this kind of sign-in (unauthorized_client).",
                ExitCodes.InvalidData,
                "Ask the identity provider's administrator to allow "
                    + (method == SignInMethod.Device ? "the device authorization grant" : "the authorization code flow with PKCE")
                    + " for client " + clientId + "."),
            "invalid_scope" => new CliException(
                "The identity provider refused the scopes " + OidcText.Shown(string.Join(' ', scopes)) + " (invalid_scope).",
                ExitCodes.InvalidData,
                "Ask the server operator to check Kyberware:Identity:Oidc:Scopes, or the identity provider's administrator to allow"
                    + " these scopes for client " + clientId + "."),
            _ => new CliException(
                "The identity provider refused the sign-in: " + Described(error, answer.ErrorDescription) + ".",
                ExitCodes.InvalidData,
                "Ask the identity provider's administrator to check client " + clientId + "."),
        };
    }

    /// <summary>An error code with its description, as a message shows them: <c>&lt;error&gt;[: &lt;description&gt;]</c>.</summary>
    /// <param name="error">The error code.</param>
    /// <param name="description">The description, or <see langword="null"/>.</param>
    /// <returns>The text, each part shortened and with its control characters replaced.</returns>
    public static string Described(string error, string? description)
    {
        ArgumentNullException.ThrowIfNull(error);
        return string.IsNullOrWhiteSpace(description)
            ? OidcText.Shown(error)
            : OidcText.Shown(error) + ": " + OidcText.Shown(description);
    }
}
