using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Configuration;

/// <summary>A unique temporary directory for one test, removed on dispose.</summary>
internal sealed class ScratchDirectory : IDisposable
{
    public ScratchDirectory()
    {
        FullPath = Path.Combine(Path.GetTempPath(), "kyberware-cli-tests-" + Path.GetRandomFileName());
        Directory.CreateDirectory(FullPath);
    }

    /// <summary>The directory itself.</summary>
    public string FullPath { get; }

    /// <summary>A configuration directory inside the scratch directory that does not exist yet.</summary>
    public string ConfigDirectory => Path.Combine(FullPath, "config");

    /// <summary>
    /// An environment whose configuration directory is <see cref="ConfigDirectory"/>, with redirected
    /// streams, the scratch directory as home and, when given, a fixed clock.
    /// </summary>
    public CliEnvironment CreateEnvironment(
        OSPlatform? platform = null,
        Dictionary<string, string?>? variables = null,
        TimeProvider? clock = null)
    {
        Dictionary<string, string?> all = new(StringComparer.Ordinal)
        {
            [CliEnvironment.ConfigDirectoryVariable] = ConfigDirectory,
        };
        if (variables is not null)
        {
            foreach (KeyValuePair<string, string?> variable in variables)
            {
                all[variable.Key] = variable.Value;
            }
        }

        return new CliEnvironment(
            all,
            platform ?? OSPlatform.Create("TEST"),
            isInputRedirected: true,
            isOutputRedirected: true,
            isErrorRedirected: true,
            homeDirectory: FullPath,
            clock: clock);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(FullPath, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary directory does not affect other tests.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }
}
