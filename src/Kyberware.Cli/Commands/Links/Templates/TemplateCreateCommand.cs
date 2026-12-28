using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// <c>kyberware links templates create</c>: a template whose values links created from it get
/// (<c>kyberware links create --template &lt;name&gt;</c>).
/// </summary>
/// <remarks>
/// The server checks only the name, the Open Graph image and the length of the values of a template; the
/// rest is checked when a link uses it. The CLI checks a rules file the way it checks the rules of a link,
/// with the lint, so a template cannot carry rules that would make every link created from it fail.
/// </remarks>
internal static class TemplateCreateCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Create a template.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        TemplateOptions options = new(edit: false);
        Option<string[]> tag = LinkOptionFactory.Tag();
        tag.Description = "A tag that links created from the template get. Repeat the option or separate tags with commas.";

        Command create = new("create", Description);
        create.Options.Add(options.Name);
        create.Options.Add(options.TargetUrl);
        create.Options.Add(options.DeeplinkPath);
        create.Options.Add(tag);
        options.AddUtmTo(create);
        options.AddOgTo(create);
        create.Options.Add(options.RulesFile);
        create.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, options, tag, token), cancellationToken);
        });
        return create;
    }

    /// <summary>Creates the template.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="options">The template options.</param>
    /// <param name="tag">The <c>--tag</c> option.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(
        CliContext context,
        TemplateOptions options,
        Option<string[]> tag,
        CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string name = TemplateRequestBuilder.ReadName(parse.GetValue(options.Name));
        Dictionary<string, string> utm = options.ReadUtm(parse);
        IReadOnlyList<RoutingRule>? rules = await TemplateCommands.ReadRulesFileAsync(
            context,
            parse.GetValue(options.RulesFile),
            cancellationToken);

        TemplateRequestBuilder builder = new()
        {
            Name = name,
            TargetUrl = parse.GetValue(options.TargetUrl),
            DeeplinkPath = parse.GetValue(options.DeeplinkPath),
            AddTags = LinkOptionParsers.SplitList(parse.GetValue(tag)),
            SetUtm = utm,
            Og = options.ReadOg(parse),
            Rules = rules,
        };

        KyberwareApiClient api = await TemplateCommands.ConnectAsync(context, cancellationToken);
        CampaignResponse created = await api.SendAsync<CreateCampaignRequest, CampaignResponse>(
            HttpMethod.Post,
            LinkApi.Campaigns,
            builder.BuildNew(),
            IdempotencyKeys.New(),
            cancellationToken);

        TemplateCommands.WriteResult(context, created);
        context.Output.Success("Template \"" + created.Name + "\" created: " + TemplateColumns.Id(created) + ".");
        context.Output.Info(
            "Use it with `kyberware links create <url> --template " + TemplateCommands.NameArgument(created.Name) + "`");
        return ExitCodes.Success;
    }
}
