namespace Kyberware.ContractTests.Architecture;

/// <summary>
/// The API client of the CLI client must work without a terminal, because the planned MCP server will use it too.
/// </summary>
/// <remarks>
/// The test reads the source files, so this project needs no reference to the CLI client.
/// </remarks>
public sealed class ApiClientBoundaryTests
{
    /// <summary>
    /// What the API client must not name: the console, of .NET or of Spectre.Console, the command-line library, and the
    /// code of the CLI client that uses them.
    /// </summary>
    private static readonly string[] TerminalCode =
        ["Console", "System.CommandLine", "Kyberware.Cli.Output", "Kyberware.Cli.Commands"];

    [Fact]
    public void ApiClient_UsesNoTerminalCode()
    {
        string[] files = Directory.GetFiles(
            Path.Combine(RepositoryLayout.Root, "src", "Kyberware.Cli", "Http"),
            "*.cs",
            SearchOption.AllDirectories);

        Assert.NotEmpty(files);

        string[] uses =
        [
            .. from file in files
               let text = File.ReadAllText(file)
               from name in TerminalCode
               where text.Contains(name, StringComparison.Ordinal)
               select "  " + Path.GetFileName(file) + " names " + name,
        ];

        Assert.True(
            uses.Length == 0,
            $"""
             The API client in src/Kyberware.Cli/Http must work without a terminal, because the planned MCP server will use it too:

             {string.Join(Environment.NewLine, uses)}

             Return the value to the command, or throw an exception, and write to the terminal in Kyberware.Cli.Output.
             """);
    }
}
