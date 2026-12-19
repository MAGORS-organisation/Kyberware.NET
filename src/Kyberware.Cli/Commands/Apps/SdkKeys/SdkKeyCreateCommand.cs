using System.CommandLine;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps.SdkKeys;

/// <summary>
/// <c>kyberware apps sdk-keys create &lt;app&gt;</c>: creates an SDK key for an app
/// (<c>POST /api/v1/apps/{id}/sdk-keys</c>, without a body) and shows its secret once.
/// </summary>
/// <remarks>
/// The secret is printed once: on one unbroken line in the table format, in the document of the JSON,
/// YAML and CSV formats. It is never stored, and no option stores it. A create whose answer was lost
/// says how to find and revoke the key that may exist (<see cref="SdkKeyOperations.CreateAsync"/>).
/// </remarks>
internal sealed class SdkKeyCreateCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Create an SDK key. Its secret is shown once.";

    /// <summary>The <c>&lt;app&gt;</c> argument.</summary>
    private readonly Argument<string?> _app = AppArgument.Create();

    /// <summary>Builds <c>kyberware apps sdk-keys create</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        SdkKeyCreateCommand create = new();
        Command command = new("create", Description);
        command.Arguments.Add(create._app);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => create.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Creates the key and shows its secret.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_app) ?? string.Empty;

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        (AppResponse app, IReadOnlyList<AppResponse>? all) =
            await AppArgument.ResolveAsync(new AppResolver(api, AccessDenied.ChangeApps), reference, cancellationToken);

        SdkKeyCreatedResponse created =
            await SdkKeyOperations.CreateAsync(api, app, AppDisplay.Reference(app, all), cancellationToken);

        switch (context.Output.Format)
        {
            case OutputFormat.Csv:
                context.Output.WriteList([created], SdkKeyColumns.CreatedCsv);
                break;
            case OutputFormat.Json or OutputFormat.Yaml:
                context.Output.WriteObject(created);
                break;
        }

        SdkKeyOperations.Write(context.Output, created, app);
        return ExitCodes.Success;
    }
}
