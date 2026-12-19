using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The browser and paste sign-in: the authorization code flow with PKCE, <c>state</c> and <c>nonce</c>, answered on a
/// loopback redirect (RFC 8252) or pasted by the user.
/// </summary>
internal static class BrowserSignIn
{
    /// <summary>The question of the paste sign-in.</summary>
    public const string PasteQuestion = "Address the browser ended on:";

    /// <summary>The warning for a pasted text that is not another sign-in's answer but no answer at all.</summary>
    private const string AnotherSignIn = "That address belongs to another sign-in. Paste the address from the sign-in started here.";

    /// <summary>
    /// Runs the sign-in: shows the address, opens the browser (or asks for the address the browser ended on), waits up
    /// to 5 minutes for the answer, checks it and exchanges its code for tokens.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="steps">The writer of the steps.</param>
    /// <param name="http">The sender of identity provider requests.</param>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <param name="discovery">The discovery document.</param>
    /// <param name="scopes">The scopes to ask for.</param>
    /// <param name="port">The port of the redirect address, or <see langword="null"/> (or 0) for a free one.</param>
    /// <param name="method"><see cref="SignInMethod.Browser"/> or <see cref="SignInMethod.Paste"/>.</param>
    /// <param name="cancellationToken">Ctrl+C; the listener is closed and nothing is stored.</param>
    /// <returns>The checked tokens; their ID token, when there is one, belongs to this sign-in.</returns>
    /// <exception cref="CliException">The sign-in failed; every failure of the oidc spec §1.4 and §1.6.</exception>
    public static async Task<OidcTokens> RunAsync(
        CliContext context,
        IOutputWriter steps,
        OidcHttp http,
        ServerSignIn server,
        OidcDiscovery discovery,
        IReadOnlyList<string> scopes,
        int? port,
        SignInMethod method,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(scopes);

        string state = OidcRandom.Token();
        string? nonce = scopes.Contains(OidcConstants.OpenIdScope, StringComparer.Ordinal) ? OidcRandom.Token() : null;
        Pkce pkce = Pkce.Create();

        await using LoopbackRedirectListener listener = LoopbackRedirectListener.Start(port ?? 0, context.Environment.Platform);
        Uri redirectUri = listener.RedirectUri;
        Uri address = AuthorizationRequest.Build(discovery, server, scopes, redirectUri, state, pkce, nonce);

        AuthorizationAnswer answer;
        using (CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            Task<AuthorizationAnswer> fromListener = listener.WaitAsync(state, waiting.Token);
            Task<AuthorizationAnswer>? pasted = null;
            try
            {
                bool launched = false;
                if (method == SignInMethod.Browser)
                {
                    steps.Info(
                        "Sign in at " + OidcHttp.Host(server.Authority)
                        + " in the browser window that opens. If none opens, open this address on this computer:");
                    steps.WriteCopyable(null, [("Address", address.AbsoluteUri)]);
                    steps.Info("Waiting up to 5 minutes for the sign-in to finish in the browser. Press Ctrl+C to stop.");
                    launched = context.Browser.TryOpen(address);
                    if (!launched)
                    {
                        steps.Info("No browser could be opened here. Open the address above in any browser, then paste the address it ends on.");
                        if (discovery.DeviceAuthorizationEndpoint is not null)
                        {
                            steps.Info("Without a browser nearby, `kyberware login --device` signs in with a code on another device.");
                        }
                    }
                }
                else
                {
                    steps.Info("Open this address in a browser on any computer and sign in:");
                    steps.WriteCopyable(null, [("Address", address.AbsoluteUri)]);
                    steps.Info(
                        "The browser then ends on an address that starts with " + redirectUri.AbsoluteUri
                        + ". If that page does not load, copy the whole address from the address bar and paste it here.");
                }

                if (!launched)
                {
                    pasted = PasteAsync(SignInWriter.PromptFor(context), steps, redirectUri, state, waiting.Token);
                }

                answer = await FirstAnswerAsync(context, fromListener, pasted, server, waiting.Token);
            }
            finally
            {
                await waiting.CancelAsync();
                if (pasted is not null)
                {
                    if (!pasted.IsCompleted)
                    {
                        // The question was still open: end its line.
                        SignInWriter.StepsConsole(context).WriteLine();
                    }

                    // A question that failed or was cancelled after the listener answered is no failure of the sign-in.
                    _ = pasted.ContinueWith(
                        task => _ = task.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
        }

        return await ExchangeAsync(context, http, server, discovery, scopes, method, answer, redirectUri, pkce, nonce, cancellationToken);
    }

    /// <summary>
    /// Asks for the address the browser ended on until the answer is one of this sign-in. The answer is never
    /// echoed: it carries the code.
    /// </summary>
    /// <param name="prompt">The prompt of the steps' stream.</param>
    /// <param name="steps">The writer of the steps, for the warnings.</param>
    /// <param name="redirectUri">The loopback redirect address.</param>
    /// <param name="state">The state of this sign-in.</param>
    /// <param name="cancellationToken">Ends the question, once the listener answered or the wait is over.</param>
    /// <returns>The answer.</returns>
    internal static async Task<AuthorizationAnswer> PasteAsync(
        IUserPrompt prompt,
        IOutputWriter steps,
        Uri redirectUri,
        string state,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(redirectUri);
        ArgumentNullException.ThrowIfNull(state);

        while (true)
        {
            string text = (await prompt.AskAsync(PasteQuestion, cancellationToken)).Trim();
            if (text.StartsWith("127.0.0.1:", StringComparison.Ordinal))
            {
                text = "http://" + text;
            }

            if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? pastedAddress)
                || !AuthorizationAnswer.IsRedirectAddress(pastedAddress, redirectUri)
                || pastedAddress.Query.Length <= 1)
            {
                steps.Warning("That is not the address the browser ended on: it starts with " + redirectUri.AbsoluteUri + ".");
                continue;
            }

            if (AuthorizationAnswer.Parse(pastedAddress, redirectUri) is { } answer
                && string.Equals(answer.State, state, StringComparison.Ordinal))
            {
                return answer;
            }

            steps.Warning(AnotherSignIn);
        }
    }

    /// <summary>
    /// Waits for the first answer in a fixed order, so runs with instant answers are deterministic: the listener, then
    /// the paste question, then the 5-minute wait of <see cref="CliContext.Delay"/>.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="fromListener">The listener's answer.</param>
    /// <param name="pasted">The pasted answer, or <see langword="null"/> without a paste question.</param>
    /// <param name="server">The server's single sign-on settings, for the timeout hint.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="CliException">No answer arrived within 5 minutes (exit code <see cref="ExitCodes.ServerError"/>).</exception>
    private static async Task<AuthorizationAnswer> FirstAnswerAsync(
        CliContext context,
        Task<AuthorizationAnswer> fromListener,
        Task<AuthorizationAnswer>? pasted,
        ServerSignIn server,
        CancellationToken cancellationToken)
    {
        if (!fromListener.IsCompleted && pasted is not { IsCompleted: true })
        {
            Task timeout = context.Delay(OidcConstants.CallbackTimeout, cancellationToken);
            _ = pasted is null
                ? await Task.WhenAny(fromListener, timeout)
                : await Task.WhenAny(fromListener, pasted, timeout);

            if (!fromListener.IsCompleted && pasted is not { IsCompleted: true })
            {
                // A cancelled wait is Ctrl+C; a completed one is the timeout.
                await timeout;
                throw new CliException(
                    "No answer from the browser arrived within 5 minutes.",
                    ExitCodes.ServerError,
                    "Run `kyberware login` again. If the identity provider showed an error about the redirect address, it must allow"
                        + " http://127.0.0.1/callback (any port) for client " + OidcText.Shown(server.ClientId) + ".");
            }
        }

        return fromListener.IsCompleted ? await fromListener : await pasted!;
    }

    /// <summary>Checks the answer and exchanges its code for tokens.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="http">The sender of identity provider requests.</param>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <param name="discovery">The discovery document.</param>
    /// <param name="scopes">The scopes the sign-in asked for.</param>
    /// <param name="method">How the sign-in runs.</param>
    /// <param name="answer">The answer, whose state is this sign-in's.</param>
    /// <param name="redirectUri">The redirect address, sent again as it was.</param>
    /// <param name="pkce">The proof key, whose verifier is sent now.</param>
    /// <param name="nonce">The nonce the ID token must carry, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The checked tokens.</returns>
    /// <exception cref="CliException">The answer or the tokens fail their checks.</exception>
    private static async Task<OidcTokens> ExchangeAsync(
        CliContext context,
        OidcHttp http,
        ServerSignIn server,
        OidcDiscovery discovery,
        IReadOnlyList<string> scopes,
        SignInMethod method,
        AuthorizationAnswer answer,
        Uri redirectUri,
        Pkce pkce,
        string? nonce,
        CancellationToken cancellationToken)
    {
        if ((answer.Issuer is not null && !string.Equals(answer.Issuer, discovery.Issuer, StringComparison.Ordinal))
            || (answer.Issuer is null && discovery.IssParameterSupported))
        {
            throw new CliException(
                "The sign-in answer names another identity provider (" + (answer.Issuer is null ? "none" : OidcText.Shown(answer.Issuer))
                    + "), so it was not used.",
                ExitCodes.InvalidData,
                OidcText.RepeatsHint);
        }

        if (string.Equals(answer.Error, OidcText.AccessDeniedError, StringComparison.Ordinal))
        {
            throw new CliException(OidcText.AccessDenied, ExitCodes.Unauthorized, OidcText.AccessDeniedHint);
        }

        if (answer.Error is { } error)
        {
            throw new CliException(
                "The identity provider ended the sign-in with the error " + TokenErrors.Described(error, answer.ErrorDescription) + ".",
                ExitCodes.InvalidData,
                "Ask the identity provider's administrator to check client " + OidcText.Shown(server.ClientId) + ": a public client"
                    + " that allows the authorization code flow with PKCE and the redirect address http://127.0.0.1/callback.");
        }

        if (answer.Code is not { } code)
        {
            throw new CliException("The sign-in answer carries no code.", ExitCodes.InvalidData, OidcText.RunLoginAgainHint);
        }

        OidcFormAnswer exchanged = await http.PostFormAsync(
            discovery.TokenEndpoint,
            [
                new KeyValuePair<string, string>("grant_type", "authorization_code"),
                new KeyValuePair<string, string>("code", code),
                new KeyValuePair<string, string>("redirect_uri", redirectUri.AbsoluteUri),
                new KeyValuePair<string, string>("client_id", server.ClientId),
                new KeyValuePair<string, string>("code_verifier", pkce.Verifier),
            ],
            cancellationToken);
        if (!exchanged.IsSuccess)
        {
            throw TokenErrors.ForExchange(exchanged, server, method, scopes);
        }

        OidcTokens tokens = OidcTokens.Read(exchanged, context.Now, server, previousRefreshToken: null);
        if (tokens.IdToken is { } idToken)
        {
            _ = IdTokenCheck.Verify(idToken, discovery.Issuer, server.ClientId, nonce);
        }

        return tokens;
    }
}
