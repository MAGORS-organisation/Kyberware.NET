using System.CommandLine;
using System.CommandLine.Parsing;

using Kyberware.Cli.Output;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The options every command accepts. They are added to the root command with
/// <see cref="Option.Recursive"/> set, so <c>kyberware whoami --json</c> and
/// <c>kyberware --json whoami</c> mean the same.
/// </summary>
internal sealed class GlobalOptions
{
    /// <summary>The values <c>--output</c> accepts, in the order help lists them.</summary>
    private const string OutputFormats = "table|json|yaml|csv";

    /// <summary>Creates the options.</summary>
    public GlobalOptions()
    {
        Profile = new Option<string?>("--profile")
        {
            Description = "The profile to use. Default: KYBERWARE_PROFILE, then the current profile.",
            HelpName = "name",
            Recursive = true,
        };

        Server = new Option<string?>("--server")
        {
            Description = "The address of the Kyberware server. Overrides KYBERWARE_SERVER and the profile.",
            HelpName = "url",
            Recursive = true,
        };

        Output = new Option<OutputFormat?>("--output")
        {
            Description = "The output format: table, json, yaml or csv. Default: table.",
            HelpName = OutputFormats,
            Recursive = true,
            CustomParser = ParseOutputFormat,
        };

        Json = new Option<bool>("--json")
        {
            Description = "Same as --output json. Wins over --output.",
            Recursive = true,
        };

        NoColor = new Option<bool>("--no-color")
        {
            Description = "Turn colors off. Setting NO_COLOR does the same.",
            Recursive = true,
        };

        Verbose = new Option<bool>("--verbose")
        {
            Description = "Show every request and its status on standard error. Credentials are never shown.",
            Recursive = true,
        };

        Yes = new Option<bool>("--yes")
        {
            Description = "Answer yes to every confirmation question.",
            Recursive = true,
        };
    }

    /// <summary><c>--profile &lt;name&gt;</c>: the profile to use.</summary>
    public Option<string?> Profile { get; }

    /// <summary><c>--server &lt;url&gt;</c>: the server address, overriding the environment and the profile.</summary>
    public Option<string?> Server { get; }

    /// <summary><c>--output table|json|yaml|csv</c>: the output format.</summary>
    public Option<OutputFormat?> Output { get; }

    /// <summary><c>--json</c>: the same as <c>--output json</c>.</summary>
    public Option<bool> Json { get; }

    /// <summary><c>--no-color</c>: no ANSI colors or styles.</summary>
    public Option<bool> NoColor { get; }

    /// <summary><c>--verbose</c>: request lines and statuses on standard error.</summary>
    public Option<bool> Verbose { get; }

    /// <summary><c>--yes</c>: answer yes to confirmation questions.</summary>
    public Option<bool> Yes { get; }

    /// <summary>Every global option, in the order help lists them.</summary>
    public IReadOnlyList<Option> All => [Profile, Server, Output, Json, NoColor, Verbose, Yes];

    /// <summary>Adds every global option to a command, normally the root command.</summary>
    /// <param name="command">The command.</param>
    public void AddTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        foreach (Option option in All)
        {
            command.Options.Add(option);
        }
    }

    /// <summary>Parses the value of <c>--output</c>, ignoring case.</summary>
    /// <param name="result">The argument of the option.</param>
    /// <returns>The format, or <see langword="null"/> after reporting an error on <paramref name="result"/>.</returns>
    private static OutputFormat? ParseOutputFormat(ArgumentResult result)
    {
        string token = result.Tokens.Count > 0 ? result.Tokens[0].Value : string.Empty;
        foreach (OutputFormat format in Enum.GetValues<OutputFormat>())
        {
            if (string.Equals(token, format.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return format;
            }
        }

        // The message does not repeat the token: a mistyped command line can put a key here.
        result.AddError("The output format must be table, json, yaml or csv.");
        return null;
    }
}
