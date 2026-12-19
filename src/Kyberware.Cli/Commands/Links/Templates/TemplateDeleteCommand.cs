using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// <c>kyberware links templates delete &lt;template&gt;</c>: deletes a template after the user typed its
/// name, or its id when the question cannot show the name as it is (<see cref="Confirmation.IsTypeable"/>),
/// or with <c>--yes</c>. Links created from it keep their values; their template id then names a
/// template that no longer exists.
/// </summary>
internal static class TemplateDeleteCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description =
        "Delete a template. Links created from it keep their values. Asks you to type its name unless --yes is given.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string> template = TemplateCommands.TemplateArgument();
        Command delete = new("delete", Description);
        delete.Arguments.Add(template);
        delete.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string? reference = parse.GetValue(template);
            return CommandRunner.RunAsync(context, token => RunAsync(context, reference, token), cancellationToken);
        });
        return delete;
    }

    /// <summary>Deletes the template.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The template's name or id.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, string? reference, CancellationToken cancellationToken)
    {
        KyberwareApiClient api = await TemplateCommands.ConnectAsync(context, cancellationToken);
        LinkTemplateResponse template = await new TemplateResolver(api).ResolveAsync(reference ?? string.Empty, cancellationToken);
        string quotedName = "\"" + template.Name + "\"";
        string id = TemplateColumns.Id(template);
        const string Consequence = " (links created from it keep their values; this cannot be undone)";
        bool typeable = Confirmation.IsTypeable(template.Name);

        bool confirmed = await Confirmation.ConfirmByTypingAsync(
            context,
            typeable
                ? "delete template " + id + Consequence
                : "delete template " + quotedName + ", whose name cannot be typed" + Consequence,
            typeable ? template.Name : id,
            "Deleting template " + quotedName,
            "delete",
            cancellationToken);
        if (!confirmed)
        {
            WriteResult(context, template, deleted: false);
            context.Output.Info("Template " + quotedName + " was kept.");
            return ExitCodes.Success;
        }

        await api.SendAsync(HttpMethod.Delete, LinkApi.Template(template.Id), IdempotencyKeys.New(), cancellationToken);
        WriteResult(context, template, deleted: true);
        context.Output.Success("Template " + quotedName + " deleted.");
        return ExitCodes.Success;
    }

    /// <summary>
    /// Writes the <see cref="TemplateDeleteResult"/> in the machine formats; the table format shows
    /// only the status line.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="template">The template.</param>
    /// <param name="deleted">Whether it was deleted.</param>
    private static void WriteResult(CliContext context, LinkTemplateResponse template, bool deleted)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new TemplateDeleteResult { Id = template.Id, Name = template.Name, Deleted = deleted });
        }
    }
}
