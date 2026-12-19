using System.Globalization;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Runs the body of a command and turns every expected failure into a message on standard error
/// and an exit code from <see cref="ExitCodes"/>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="CliException"/>: its message, hint and exit code.</item>
/// <item><see cref="KyberwareApiException"/>: translated by <see cref="ProblemTranslator"/>.</item>
/// <item><see cref="OperationCanceledException"/> after cancellation (Ctrl+C): <see cref="ExitCodes.Cancelled"/>.</item>
/// </list>
/// With <c>--verbose</c> a failed request also shows the request line, the HTTP status, the problem
/// type and the server's trace identifier.
/// <para>
/// In a token session (<see cref="CliContext.CredentialKind"/> is <see cref="CredentialKind.Token"/>), whose
/// caller has a role and no scopes, refusals are worded for the session: a refusal of
/// <see cref="AccessDenied"/> by <see cref="AccessDenied.ForToken"/>, any other 403 and a 401 by
/// <see cref="AccessDenied.ForTokenStatus"/> when it gives a wording. Exit code, cause, request line and trace
/// identifier stay as they are.
/// </para>
/// </remarks>
internal static class CommandRunner
{
    /// <summary>Runs a command body.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="body">The command; returns the exit code.</param>
    /// <param name="cancellationToken">Cancelled when the user presses Ctrl+C.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> RunAsync(
        CliContext context,
        Func<CancellationToken, Task<int>> body,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(body);

        try
        {
            return await body(cancellationToken);
        }
        catch (CliException ex)
        {
            KyberwareApiException? request = ex.InnerException as KyberwareApiException;
            (string text, string? hint) = ForCredential(context, ex, request);
            string message = context.Verbose && request is not null ? text + "\n" + DescribeRequest(request) : text;
            context.Output.Error(new CliError(message, hint, ex.ExitCode), context.Verbose, request?.Problem?.TraceId);
            return ex.ExitCode;
        }
        catch (KyberwareApiException ex)
        {
            CliError error = ProblemTranslator.Translate(ex);
            if (ex.StatusCode is 401 or 403 && TokenWording(context, ex.StatusCode) is { } worded)
            {
                error = error with { Message = worded.Message, Hint = worded.Hint };
            }
            else if (ex.StatusCode == 401 && UnauthorizedHint(context) is { } hint)
            {
                error = error with { Hint = hint };
            }

            if (context.Verbose)
            {
                error = error with { Message = error.Message + "\n" + DescribeRequest(ex) };
            }

            context.Output.Error(error, context.Verbose, ex.Problem?.TraceId);
            return error.ExitCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            context.Output.Error(new CliError("The command was cancelled.", null, ExitCodes.Cancelled), verbose: false, traceId: null);
            return ExitCodes.Cancelled;
        }
    }

    /// <summary>The <c>--verbose</c> line of a failed request: request line, status and problem type.</summary>
    /// <param name="ex">The failure.</param>
    /// <returns>The line.</returns>
    internal static string DescribeRequest(KyberwareApiException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        string line = string.Create(
            CultureInfo.InvariantCulture,
            $"The server answered {ex.Method} {ex.Path} with HTTP {ex.StatusCode}");
        return ex.Problem?.Type is { Length: > 0 } type ? line + " (problem type " + type + ")." : line + ".";
    }

    /// <summary>
    /// The message and hint of a <see cref="CliException"/> for the credential of the session: unchanged for an API
    /// key; in a token session a refusal of <see cref="AccessDenied"/> through <see cref="AccessDenied.ForToken"/>,
    /// and another failure caused by a 403 through <see cref="AccessDenied.ForTokenStatus"/> when it gives a wording.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="ex">The failure.</param>
    /// <param name="request">The failed request the failure carries as its cause, or <see langword="null"/>.</param>
    /// <returns>The message and hint to show.</returns>
    private static (string Message, string? Hint) ForCredential(CliContext context, CliException ex, KyberwareApiException? request)
    {
        if (context.CredentialKind != CredentialKind.Token)
        {
            return (ex.Message, ex.Hint);
        }

        if (ex.Access is { } access)
        {
            return AccessDenied.ForToken(access);
        }

        // A refusal worded for API keys elsewhere, such as a missing scope, says nothing true about a role.
        if (request is { StatusCode: 403 } && TokenWording(context, 403) is { } worded)
        {
            return worded;
        }

        return (ex.Message, ex.Hint);
    }

    /// <summary>The wording of a generic 401 or 403 in a token session, or <see langword="null"/> for none.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="status">The HTTP status, 401 or 403.</param>
    /// <returns>The message and hint, or <see langword="null"/> outside a token session or when there is none.</returns>
    private static (string Message, string Hint)? TokenWording(CliContext context, int status) =>
        context.CredentialKind == CredentialKind.Token
            ? AccessDenied.ForTokenStatus(status, ChosenProfile(context) is { } name ? " --profile " + name : string.Empty)
            : null;

    /// <summary>The profile name <c>--profile</c> or <c>KYBERWARE_PROFILE</c> chose, which a hint has to name too.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <returns>The name, or <see langword="null"/> when neither chose the profile.</returns>
    private static string? ChosenProfile(CliContext context) =>
        context.ProfileOverride ?? context.Environment.Get(CliEnvironment.ProfileVariable);

    /// <summary>
    /// The hint for a refused credential when the general one would not help: the key came from
    /// <c>KYBERWARE_API_KEY</c>, which signing in again cannot replace, or the command ran with a
    /// profile other than the current one, which a plain <c>kyberware login</c> would not sign in.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <returns>The hint, or <see langword="null"/> to keep the general one.</returns>
    internal static string? UnauthorizedHint(CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Environment.Get(CliEnvironment.ApiKeyVariable) is not null)
        {
            return "KYBERWARE_API_KEY holds a key the server refuses. Replace it, or unset it to use the stored key.";
        }

        // --profile or KYBERWARE_PROFILE chose the profile, so the command has to name it too.
        string? name = ChosenProfile(context);
        return name is null ? null : "Sign in to this profile with `kyberware login --profile " + name + "`.";
    }
}
