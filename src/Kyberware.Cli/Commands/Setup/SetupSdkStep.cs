using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Overview;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// Step 5 of <c>kyberware setup</c>, the SDK key, which is optional: without an app there is nothing to
/// do; when the first read found an active key the step is done; otherwise it offers a key per app, in
/// list order, and shows each created secret once.
/// </summary>
internal static class SetupSdkStep
{
    /// <summary>Runs the step.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the step is done.</returns>
    /// <exception cref="CliException">
    /// The key may not change apps, the answer that carried a secret was lost, or the request ended
    /// without an answer (<c>OneTimeSecret</c>).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server refused a key in a way that stops setup.</exception>
    public static async Task RunAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wizard);

        if (wizard.Apps.Count == 0)
        {
            return;
        }

        if (wizard.Snapshot.SdkKey.Value is not null)
        {
            wizard.WriteDone(SetupChecklist.SdkKeyItem(wizard.Current));
            return;
        }

        foreach (AppResponse app in wizard.Apps)
        {
            string title = AppDisplay.Title(app);
            if (!await wizard.Prompt.ConfirmAsync(SetupQuestions.CreateSdkKey(title), false, cancellationToken))
            {
                continue;
            }

            SdkKeyCreatedResponse created =
                await SdkKeyOperations.CreateAsync(wizard.Api, app, AppDisplay.Reference(app, wizard.Apps), cancellationToken);
            SdkKeyOperations.Write(wizard.Output, created, app);
        }
    }
}
