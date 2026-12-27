using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// <c>kyberware links templates edit &lt;template&gt;</c>: changes the members whose options are given
/// and keeps the others.
/// </summary>
/// <remarks>
/// The request has only the members that the options name. The server replaces a list or an object as a
/// whole, so the command reads the template and applies the options to these members (§1.1 order: clear,
/// remove, set). Links created from the template earlier keep their values.
/// </remarks>
internal sealed class TemplateEditCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Change a template. Only the options you give change.";

    /// <summary>The message when no option that changes the template was given.</summary>
    public const string NothingToChange = "Nothing to change. Name at least one option, for example --name.";

    /// <summary>The information line after a change.</summary>
    public const string KeepValuesInfo = "Links created from it earlier keep their values.";

    /// <summary>The <c>&lt;template&gt;</c> argument.</summary>
    private readonly Argument<string> _template = TemplateCommands.TemplateArgument();

    /// <summary>The options <c>create</c> has too.</summary>
    private readonly TemplateOptions _options = new(edit: true);

    /// <summary><c>--tags &lt;list&gt;</c>: replaces every tag.</summary>
    private readonly Option<string?> _tags = LinkOptionFactory.Tags();

    /// <summary><c>--tag &lt;tag&gt;</c>: adds a tag, as <c>--add-tag</c> does.</summary>
    private readonly Option<string[]> _tag = LinkOptionFactory.Tag();

    /// <summary><c>--add-tag &lt;tag&gt;</c>.</summary>
    private readonly Option<string[]> _addTag = LinkOptionFactory.AddTag();

    /// <summary><c>--remove-tag &lt;tag&gt;</c>.</summary>
    private readonly Option<string[]> _removeTag = LinkOptionFactory.RemoveTag();

    /// <summary><c>--remove-utm &lt;key&gt;</c>.</summary>
    private readonly Option<string[]> _removeUtm = LinkOptionFactory.RemoveUtm();

    /// <summary><c>--clear-utm</c>.</summary>
    private readonly Option<bool> _clearUtm = LinkOptionFactory.ClearUtm();

    /// <summary><c>--clear-og</c>.</summary>
    private readonly Option<bool> _clearOg = LinkOptionFactory.ClearOg();

    /// <summary><c>--clear-rules</c>.</summary>
    private readonly Option<bool> _clearRules = new("--clear-rules")
    {
        Description = "Remove every routing rule from the template. Excludes --rules-file.",
    };

    /// <summary>Creates the options of one command.</summary>
    private TemplateEditCommand()
    {
        _tags.Description = "Replace all tags with this comma-separated list; \"\" removes every tag. "
            + "Excludes --tag, --add-tag and --remove-tag.";
        _tag.Description = "Add a tag, as --add-tag does. Repeat the option or separate tags with commas.";
    }

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new TemplateEditCommand().Build(services);
    }

    /// <summary>Stops the command when two options that exclude each other were both given.</summary>
    /// <param name="first">The option that was given.</param>
    /// <param name="second">The other option.</param>
    /// <param name="secondGiven">Whether the other option was given too.</param>
    /// <exception cref="CliException">Both were given (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static void EnsureNotBoth(Option first, Option second, bool secondGiven)
    {
        if (secondGiven)
        {
            throw new CliException("Use either " + first.Name + " or " + second.Name + ", not both.", ExitCodes.Usage);
        }
    }

    /// <summary>Builds the command over this instance's options.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private Command Build(CliServices services)
    {
        Command command = new("edit", Description);
        command.Arguments.Add(_template);
        command.Options.Add(_options.Name);
        command.Options.Add(_options.TargetUrl);
        command.Options.Add(_options.DeeplinkPath);
        command.Options.Add(_tags);
        command.Options.Add(_tag);
        command.Options.Add(_addTag);
        command.Options.Add(_removeTag);
        _options.AddUtmTo(command);
        command.Options.Add(_removeUtm);
        command.Options.Add(_clearUtm);
        _options.AddOgTo(command);
        command.Options.Add(_clearOg);
        command.Options.Add(_options.RulesFile);
        command.Options.Add(_clearRules);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Changes the template.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string? replaceTags = parse.GetValue(_tags);
        IReadOnlyList<string> tag = LinkOptionParsers.SplitList(parse.GetValue(_tag));
        IReadOnlyList<string> addTag = LinkOptionParsers.SplitList(parse.GetValue(_addTag));
        IReadOnlyList<string> removeTag = LinkOptionParsers.SplitList(parse.GetValue(_removeTag));
        string? rulesFile = parse.GetValue(_options.RulesFile);
        bool clearRules = parse.GetValue(_clearRules);

        if (replaceTags is not null)
        {
            EnsureNotBoth(_tags, _tag, tag.Count > 0);
            EnsureNotBoth(_tags, _addTag, addTag.Count > 0);
            EnsureNotBoth(_tags, _removeTag, removeTag.Count > 0);
        }

        if (rulesFile is not null)
        {
            EnsureNotBoth(_options.RulesFile, _clearRules, clearRules);
        }

        string? name = _options.ReadName(parse);
        Dictionary<string, string> utm = _options.ReadUtm(parse);
        IReadOnlyList<RoutingRule>? rules = await TemplateCommands.ReadRulesFileAsync(context, rulesFile, cancellationToken);

        TemplateRequestBuilder builder = new()
        {
            Name = name,
            TargetUrl = parse.GetValue(_options.TargetUrl),
            DeeplinkPath = parse.GetValue(_options.DeeplinkPath),
            ReplaceTags = replaceTags is null ? null : LinkOptionParsers.SplitList([replaceTags]),
            AddTags = [.. tag, .. addTag],
            RemoveTags = removeTag,
            SetUtm = utm,
            RemoveUtm = LinkOptionParsers.SplitList(parse.GetValue(_removeUtm)),
            ClearUtm = parse.GetValue(_clearUtm),
            Og = _options.ReadOg(parse),
            ClearOg = parse.GetValue(_clearOg),
            Rules = rules,
            ClearRules = clearRules,
        };

        if (!builder.HasChanges)
        {
            throw new CliException(NothingToChange, ExitCodes.Usage);
        }

        KyberwareApiClient api = await TemplateCommands.ConnectAsync(context, cancellationToken);
        CampaignResponse current = await new TemplateResolver(api).ResolveAsync(
            parse.GetValue(_template) ?? string.Empty,
            cancellationToken);
        CampaignResponse updated = await api.SendAsync<UpdateCampaignRequest, CampaignResponse>(
            HttpMethod.Patch,
            LinkApi.Campaign(current.Id),
            builder.Apply(current),
            IdempotencyKeys.New(),
            cancellationToken);

        TemplateCommands.WriteResult(context, updated);
        context.Output.Success("Template \"" + updated.Name + "\" updated.");
        context.Output.Info(KeepValuesInfo);
        return ExitCodes.Success;
    }
}
