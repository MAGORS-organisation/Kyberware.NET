namespace Kyberware.Cli.Tests.Completion;

/// <summary>Finds the shells the smoke tests run, on <c>PATH</c> and in fixed places.</summary>
internal static class ShellLocator
{
    /// <summary>
    /// Every existing file of a program: the directories of <c>PATH</c> in order (with the extensions of
    /// <c>PATHEXT</c> on Windows), then the given full paths; each full path once.
    /// </summary>
    public static List<string> FindAll(string name, params string[] fixedPaths)
    {
        List<string> found = [];
        HashSet<string> seen = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string[] extensions = OperatingSystem.IsWindows()
            ? [string.Empty, .. (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)]
            : [string.Empty];
        IEnumerable<string?> candidates = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(directory => extensions.Select(extension => SafeCombine(directory, name + extension)))
            .Concat(fixedPaths);
        foreach (string? candidate in candidates)
        {
            if (candidate is not null && File.Exists(candidate) && seen.Add(Path.GetFullPath(candidate)))
            {
                found.Add(Path.GetFullPath(candidate));
            }
        }

        return found;
    }

    /// <summary>The first file of a program on <c>PATH</c>, or <see langword="null"/>.</summary>
    public static string? Find(string name, params string[] fixedPaths)
    {
        List<string> all = FindAll(name, fixedPaths);
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>A path in a directory of <c>PATH</c>, or <see langword="null"/> when the entry is not a usable directory name.</summary>
    private static string? SafeCombine(string directory, string file)
    {
        try
        {
            return Path.Combine(directory.Trim('"'), file);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
