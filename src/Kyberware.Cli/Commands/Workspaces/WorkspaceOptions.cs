using System.CommandLine;

using Kyberware.Cli.Workspaces;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// The options <c>workspace edit</c>, <c>workspaces create</c> and <c>workspaces edit</c> share:
/// <c>--name</c> and <c>--consent-mode</c>, read with the checks of <see cref="WorkspaceInputs"/>.
/// </summary>
/// <remarks>
/// <c>--consent-mode</c> completes to the three modes, and its help label names them, as the part 6 option of
/// <c>domains</c> does.
/// </remarks>
internal sealed class WorkspaceOptions
{
    /// <summary>The help label of <c>--consent-mode</c>.</summary>
    public const string ConsentModeHelpName = "off|aggregate_only|full";

    /// <summary>The help text of <c>--name</c> on the edit commands.</summary>
    public const string EditNameDescription = "The new display name, up to 200 characters.";

    /// <summary>The help text of <c>--name</c> on <c>workspaces create</c>.</summary>
    public const string CreateNameDescription = "The display name, up to 200 characters. Default: the slug.";

    /// <summary>The help text of <c>--consent-mode</c> on the edit commands.</summary>
    public const string EditConsentModeDescription =
        "What the links of the workspace may collect about their visitors: off, aggregate_only or full. Matching installs to clicks"
        + " (deferred deep linking) needs full.";

    /// <summary>The help text of <c>--consent-mode</c> on <c>workspaces create</c>.</summary>
    public const string CreateConsentModeDescription =
        "What the links of the workspace may collect about their visitors: off, aggregate_only or full. Default: the server's setting,"
        + " aggregate_only unless the server sets another.";

    /// <summary>Creates the options of one command.</summary>
    /// <param name="create"><see langword="true"/> for <c>workspaces create</c>, whose help names the defaults.</param>
    public WorkspaceOptions(bool create)
    {
        Name = new Option<string?>("--name")
        {
            Description = create ? CreateNameDescription : EditNameDescription,
            HelpName = "name",
            Arity = ArgumentArity.ExactlyOne,
        };
        ConsentMode = new Option<string?>("--consent-mode")
        {
            Description = create ? CreateConsentModeDescription : EditConsentModeDescription,
            HelpName = ConsentModeHelpName,
            Arity = ArgumentArity.ExactlyOne,
        };
        ConsentMode.CompletionSources.Add(ConsentModes.Off, ConsentModes.AggregateOnly, ConsentModes.Full);
    }

    /// <summary><c>--name &lt;name&gt;</c>.</summary>
    public Option<string?> Name { get; }

    /// <summary><c>--consent-mode &lt;mode&gt;</c>.</summary>
    public Option<string?> ConsentMode { get; }

    /// <summary>Adds the options to a command: <c>--name</c>, then <c>--consent-mode</c>.</summary>
    /// <param name="command">The command.</param>
    public void AddTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Options.Add(Name);
        command.Options.Add(ConsentMode);
    }

    /// <summary>Reads <c>--name</c>.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns><see langword="null"/> when the option was not given; else the trimmed name.</returns>
    /// <exception cref="CliException">The name is empty or too long (M5, exit code <see cref="ExitCodes.Usage"/>).</exception>
    public string? ReadName(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        return parse.GetValue(Name) is { } text ? WorkspaceInputs.ParseName(text) : null;
    }

    /// <summary>Reads <c>--consent-mode</c>.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns><see langword="null"/> when the option was not given; else the mode in lower case.</returns>
    /// <exception cref="CliException">The value is not one of the modes (M6, exit code <see cref="ExitCodes.Usage"/>).</exception>
    public string? ReadConsentMode(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        return parse.GetValue(ConsentMode) is { } text ? WorkspaceInputs.ParseConsentMode(text) : null;
    }
}
