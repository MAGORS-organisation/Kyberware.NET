using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Apps;

/// <summary>
/// Creates an SDK key for an app and shows its secret once, for <c>apps sdk-keys create</c> and
/// <c>setup</c>.
/// </summary>
internal static class SdkKeyOperations
{
    /// <summary>The note after a created SDK key.</summary>
    public const string Note =
        "Put it in the Kyberware SDK configuration of the app. It can only call the SDK endpoints (install and link resolution,"
        + " events, login hints); it cannot read or change the workspace, so it may ship inside the app.";

    /// <summary>What the lost-secret message calls the created key.</summary>
    private const string What = "The SDK key";

    /// <summary>The placeholder for the prefix in a suggested command when the prefix is not known.</summary>
    private const string PrefixPlaceholder = "<prefix>";

    /// <summary>
    /// Creates an SDK key: <c>POST /api/v1/apps/{id}/sdk-keys</c> without a body and with a fresh
    /// idempotency key.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="app">The app the key is for.</param>
    /// <param name="appReference">How commands name the app, normally <see cref="AppDisplay.Reference"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The created key with its secret.</returns>
    /// <exception cref="CliException">
    /// The key may not change apps (<c>AccessDenied.ChangeApps</c>, exit code 4); a retry found the
    /// key created by an earlier attempt whose answer was lost (<c>OneTimeSecret.Lost</c>, exit
    /// code 1); the request ended without a readable answer, so a key may have been created
    /// (<c>OneTimeSecret.MaybeCreated</c>, exit code 1, or 130 when it was cancelled).
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other refusal, for example 404 for an app removed meanwhile.</exception>
    public static async Task<SdkKeyCreatedResponse> CreateAsync(
        KyberwareApiClient api,
        AppResponse app,
        string appReference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(appReference);

        string listCommand = "kyberware apps sdk-keys list " + appReference;
        string revokeCommand = "kyberware apps sdk-keys revoke " + appReference + " ";
        try
        {
            return await api.SendAsync<SdkKeyCreatedResponse>(
                HttpMethod.Post,
                AppApi.SdkKeys(app.Id),
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeApps(ex);
        }
        catch (KyberwareApiException ex) when (OneTimeSecret.IsLost(ex))
        {
            throw OneTimeSecret.Lost(ex, What, revokeCommand + (OneTimeSecret.IssuedReference(ex) ?? PrefixPlaceholder));
        }
        catch (CliException ex) when (!ex.IsRedirect)
        {
            // No readable answer: the key may exist without its secret having reached the CLI. A redirect
            // never reached the endpoint, so nothing was created and it is reported as it is.
            throw OneTimeSecret.MaybeCreated(ex, listCommand, revokeCommand + PrefixPlaceholder);
        }
        catch (OperationCanceledException ex)
        {
            throw OneTimeSecret.MaybeCreated(ex, listCommand, revokeCommand + PrefixPlaceholder);
        }
    }

    /// <summary>
    /// Writes a created SDK key: <c>✓ SDK key created for &lt;title&gt;.</c>, the secret on one unwrapped
    /// line with the copy warning (<c>OneTimeSecret.Write</c>, table format only), then
    /// <see cref="Note"/> as Info.
    /// </summary>
    /// <remarks>
    /// In the machine formats the status lines go to standard error and the secret is left to the
    /// document the caller writes.
    /// </remarks>
    /// <param name="output">The output.</param>
    /// <param name="created">The created key.</param>
    /// <param name="app">The app the key is for.</param>
    public static void Write(IOutputWriter output, SdkKeyCreatedResponse created, AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(created);
        ArgumentNullException.ThrowIfNull(app);

        output.Success("SDK key created for " + AppDisplay.Title(app) + ".");
        OneTimeSecret.Write(output, created.Secret);
        output.Info(Note);
    }
}
