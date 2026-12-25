using System.Text.RegularExpressions;

namespace Kyberware.ContractTests.Architecture;

/// <summary>
/// The API client of the CLI client must work without a terminal, because the planned MCP server will use it too.
/// </summary>
/// <remarks>
/// The test reads the source files, so this project needs no reference to the CLI client. A list of forbidden names would
/// always miss one, for example a type that only holds the console. So the test knows what the API client may use, and
/// finds each other type of the CLI client.
/// </remarks>
public sealed partial class ApiClientBoundaryTests
{
    /// <summary>What the API client uses of the rest of the CLI client. Nothing here needs a terminal.</summary>
    private static readonly string[] Permitted =
    [
        "CliApplication.ProductVersion",
        "CliException",
        "ExitCodes",
        "IAccessTokenSource",
        "LocalFiles.SafeFileName",
        "TokenSourceLog",
    ];

    /// <summary>
    /// The console, of .NET or of Spectre.Console, the command-line library, and the namespaces of the CLI client that use
    /// them.
    /// </summary>
    private static readonly string[] TerminalCode =
        ["Console", "System.CommandLine", "Kyberware.Cli.Output", "Kyberware.Cli.Commands"];

    private static readonly string CliClient = Path.Combine(RepositoryLayout.Root, "src", "Kyberware.Cli");

    /// <summary>The types that the CLI client declares outside its API client.</summary>
    private static readonly HashSet<string> OtherTypes =
    [
        .. from file in SourceFiles(ofTheApiClient: false)
           from Match type in TypeDeclaration().Matches(File.ReadAllText(file))
           select type.Groups[1].Value,
    ];

    [Fact]
    public void ApiClient_UsesNoTerminalCode()
    {
        string[] files = [.. SourceFiles(ofTheApiClient: true)];

        Assert.NotEmpty(files);

        string[] uses =
        [
            .. from file in files
               from name in ForbiddenNames(File.ReadAllText(file))
               select "  " + Path.GetFileName(file) + " names " + name,
        ];

        Assert.True(
            uses.Length == 0,
            $"""
             The API client in src/Kyberware.Cli/Http must work without a terminal, because the planned MCP server will use it too:

             {string.Join(Environment.NewLine, uses)}

             Return the value to the command, or throw an exception, and let the command write to the terminal. Only if a type works without a terminal, add it to {nameof(Permitted)} in this test.
             """);
    }

    [Theory]
    [InlineData("static void Write(CliContext context) => context.Output.Info(\"text\");", "CliContext")]
    [InlineData("static void Write(Output.OutputWriter writer) => writer.Info(\"text\");", "OutputWriter")]
    [InlineData("static bool Ask(IUserPrompt prompt) => prompt.Confirm(\"text\");", "IUserPrompt")]
    [InlineData("string text = LocalFiles.ReadText(path);", "LocalFiles")]
    [InlineData("using Kyberware.Cli.Output;", "Kyberware.Cli.Output")]
    [InlineData("AnsiConsole.WriteLine(\"text\");", "Console")]
    public void AnotherPartOfTheCliClient_IsFound(string code, string name) =>
        Assert.Equal([name], ForbiddenNames(code));

    [Theory]
    [InlineData("throw new CliException(\"text\", ExitCodes.ServerError);")]
    [InlineData("string name = LocalFiles.SafeFileName(suggested, extension);")]
    [InlineData("string url = \"https://example.com\"; // The command writes it with CliContext.Output.")]
    public void WhatTheApiClientMayUse_IsNotFound(string code) =>
        Assert.Empty(ForbiddenNames(code));

    /// <summary>The names in a source file that the API client must not use. A comment can have them.</summary>
    private static IEnumerable<string> ForbiddenNames(string source)
    {
        string code = Comment().Replace(source, string.Empty);
        IEnumerable<string> types =
            from Match word in Word().Matches(code)
            let name = word.Groups[1].Value
            where OtherTypes.Contains(name)
            where !Permitted.Contains(name) && !Permitted.Contains(name + "." + word.Groups[2].Value)
            select name;

        return types
            .Concat(TerminalCode.Where(name => code.Contains(name, StringComparison.Ordinal)))
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>The source files of the API client, or those of the rest of the CLI client.</summary>
    private static IEnumerable<string> SourceFiles(bool ofTheApiClient) =>
        from file in Directory.EnumerateFiles(CliClient, "*.cs", SearchOption.AllDirectories)
        let directory = Path.GetRelativePath(CliClient, file).Split(Path.DirectorySeparatorChar)[0]
        where directory != "obj" && (directory == "Http") == ofTheApiClient
        select file;

    /// <summary>The declaration of a type that is not inside another one: it starts at the beginning of the line.</summary>
    [GeneratedRegex(@"^(?:[a-z]+ )*(?:class|struct|interface|enum|record(?: class| struct)?) (\w+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex TypeDeclaration();

    /// <summary>A name, and the member after it.</summary>
    [GeneratedRegex(@"\b(\w+)\b(?=(?:\.(\w+))?)", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    /// <summary>A comment up to the end of the line, but not the address after <c>https:</c>.</summary>
    [GeneratedRegex(@"(?<!:)//.*", RegexOptions.CultureInvariant)]
    private static partial Regex Comment();
}
