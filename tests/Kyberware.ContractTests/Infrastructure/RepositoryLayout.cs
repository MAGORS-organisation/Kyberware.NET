namespace Kyberware.ContractTests.Infrastructure;

/// <summary>
/// Locates the checked-out repository from the test binary.
/// </summary>
/// <remarks>
/// The committed contract files are read from the source tree rather than from the build output.
/// A copied file would let a regeneration land in <c>bin</c> and never reach the commit, which is the
/// one failure mode a contract baseline must not have: the gate would pass locally, pass in CI, and
/// still let the breaking change through because the thing being compared was itself the new
/// document.
/// </remarks>
public static class RepositoryLayout
{
    /// <summary>Root of the checkout, found by walking up to the solution file.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>Directory holding the committed contract baselines and schemas.</summary>
    public static string ContractsDirectory { get; } =
        Path.Combine(Root, "tests", "Kyberware.ContractTests", "Contracts");

    /// <summary>Reads a file of the checkout.</summary>
    /// <param name="path">The path below <see cref="Root"/>, with <c>/</c> between its parts.</param>
    /// <returns>The file's text with line endings normalized to <c>\n</c>.</returns>
    public static string Read(string path) => File.ReadAllText(Path.Combine(Root, path)).ReplaceLineEndings("\n");

    /// <summary>Reads a committed contract file.</summary>
    /// <param name="fileName">File name inside <see cref="ContractsDirectory"/>.</param>
    /// <returns>The file's text with line endings normalized to <c>\n</c>.</returns>
    public static string ReadContract(string fileName) => Read("tests/Kyberware.ContractTests/Contracts/" + fileName);

    /// <summary>The source folder of a service, with the <c>appsettings.json</c> that it ships with.</summary>
    /// <typeparam name="TService">A type of the service.</typeparam>
    /// <returns>The folder. It is the content root of a service that a test starts.</returns>
    /// <remarks>
    /// The folder of the test binary is no content root: each service has a file with this name, and the build keeps the one with
    /// the later time. So a service can get the settings of the other one there.
    /// </remarks>
    public static string FolderOf<TService>() => Path.Combine(Root, "src", typeof(TService).Assembly.GetName().Name!);

    private static string FindRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Kyberware.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "The repository root was not found above " + AppContext.BaseDirectory +
            ". The contract tests read their committed baselines from the source tree.");
    }
}
