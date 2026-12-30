using Kyberware.Cli.Configuration;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The audience of a sign-in decides which servers accept its token. The address of the server needs no answer of the
/// user. Another audience needs one, because the server chooses it and then gets the token.
/// </summary>
internal static class SignInAudience
{
    /// <summary>The question about an audience that is not the address of the server.</summary>
    public const string Question =
        "The server gets a token that each server with this audience accepts. Do you want to sign in to this server?";

    /// <summary>
    /// Whether two audiences are the same for a Kyberware server: ordinal, one <c>/</c> at the end aside, as the
    /// control plane compares the <c>aud</c> of a token.
    /// </summary>
    /// <param name="one">An audience.</param>
    /// <param name="other">Another one.</param>
    /// <returns><see langword="true"/> when they are the same.</returns>
    public static bool Same(string one, string other) =>
        string.Equals(OidcDiscovery.WithoutTrailingSlash(one), OidcDiscovery.WithoutTrailingSlash(other), StringComparison.Ordinal);

    /// <summary>Whether an audience is the origin of a server: its scheme, host and port, and nothing more than a <c>/</c>.</summary>
    /// <param name="audience">The audience.</param>
    /// <param name="server">The address that the user gave.</param>
    /// <returns><see langword="true"/> when only this server has the audience.</returns>
    public static bool IsOriginOf(string audience, Uri server)
    {
        ArgumentNullException.ThrowIfNull(audience);
        ArgumentNullException.ThrowIfNull(server);

        return Uri.TryCreate(audience, UriKind.Absolute, out Uri? address)
            && string.Equals(address.Scheme, server.Scheme, StringComparison.Ordinal)
            && string.Equals(address.IdnHost, server.IdnHost, StringComparison.OrdinalIgnoreCase)
            && address.Port == server.Port
            && address.UserInfo.Length == 0
            && address.PathAndQuery == "/"
            && address.Fragment.Length == 0;
    }

    /// <summary>
    /// Makes sure that the user accepts the audience: with <c>--audience</c>, with the recorded answer of the profile, or
    /// with the question. Nothing is sent to the identity provider before.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="steps">The writer of the steps.</param>
    /// <param name="request">What <c>kyberware login</c> decided.</param>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns><see langword="true"/> when the user accepted the audience; <see langword="false"/> when no answer was necessary.</returns>
    /// <exception cref="CliException">
    /// <c>--audience</c> has another value (exit code <see cref="ExitCodes.InvalidData"/>), there is no terminal to ask in
    /// (exit code <see cref="ExitCodes.Usage"/>), or the answer is no (exit code <see cref="ExitCodes.Cancelled"/>).
    /// </exception>
    public static async Task<bool> AcceptAsync(
        CliContext context,
        IOutputWriter steps,
        OidcLoginRequest request,
        ServerSignIn server,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(server);

        if (request.Audience is { } expected && !Same(expected, server.Audience))
        {
            throw new CliException(
                "The server names the audience " + OidcText.Shown(server.Audience) + ", but --audience has the value "
                    + OidcText.Shown(expected) + ".",
                ExitCodes.InvalidData,
                "Compare the server address and the audience with the values that the server operator gave you.");
        }

        if (IsOriginOf(server.Audience, request.Server))
        {
            return false;
        }

        if (request.Audience is not null || IsRecorded(request, server))
        {
            return true;
        }

        steps.Info("The sign-in token of this server is not only for the address of this server:");
        steps.WriteCopyable(
            null,
            [
                ("Server", request.ServerAddress),
                ("Identity provider", OidcText.Shown(server.Authority.OriginalString)),
                ("Client ID", OidcText.Shown(server.ClientId)),
                ("Audience", OidcText.Shown(server.Audience)),
            ]);
        if (context.Environment.IsInputRedirected || !SignInWriter.StepsOnTerminal(context))
        {
            // The value stays out of the command: the user must get it from the operator and not from this server.
            throw new CliException(
                "This sign-in needs your answer about the audience, and there is no terminal to ask in.",
                ExitCodes.Usage,
                "Ask the server operator for the audience. If it is the audience above, run `kyberware login"
                    + CliContext.ProfileFlag(request.ProfileName) + " --server " + request.ServerAddress + Option(request.Method)
                    + " --audience <audience>`.");
        }

        if (!await SignInWriter.PromptFor(context).ConfirmAsync(Question, defaultAnswer: false, cancellationToken))
        {
            throw new CliException(
                "You stopped the sign-in. The server got no token.",
                ExitCodes.Cancelled,
                "Ask the server operator for the server address and the audience.");
        }

        return true;
    }

    /// <summary>Whether the profile has the answer for this server and these values.</summary>
    /// <param name="request">What <c>kyberware login</c> decided.</param>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <returns><see langword="true"/> when no value changed since the answer.</returns>
    private static bool IsRecorded(OidcLoginRequest request, ServerSignIn server) =>
        request.Existing is { Oidc: { AudienceAccepted: true, Issuer: { } issuer } oidc } existing
        && ServerAddress.Same(existing.Server, request.Server)
        && string.Equals(
            OidcDiscovery.WithoutTrailingSlash(issuer),
            OidcDiscovery.WithoutTrailingSlash(server.Authority.OriginalString),
            StringComparison.Ordinal)
        && string.Equals(oidc.ClientId, server.ClientId, StringComparison.Ordinal)
        && string.Equals(oidc.Audience, server.Audience, StringComparison.Ordinal);

    /// <summary>The option of a kind of sign-in, for the command of a hint.</summary>
    /// <param name="method">How the sign-in runs.</param>
    /// <returns>The option, after a space.</returns>
    private static string Option(SignInMethod method) => method switch
    {
        SignInMethod.Device => " --device",
        SignInMethod.Paste => " --no-browser",
        _ => " --sso",
    };
}
