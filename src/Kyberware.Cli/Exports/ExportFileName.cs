using System.Globalization;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Exports;

/// <summary>
/// Where <c>kyberware export</c> saves the archive: the file <c>-o</c> names; inside the directory <c>-o</c>
/// names, under the default name; or under the default name in the current directory.
/// </summary>
/// <remarks>
/// The default name is the one the server suggests (<c>kyberware-export-&lt;slug&gt;-&lt;time&gt;.zip</c>) when it
/// is safe to save under (<see cref="LocalFiles.SafeFileName"/>: safe characters only, ending in <c>.zip</c>),
/// so a server can never choose a name such as <c>git.cmd</c>; otherwise
/// <c>kyberware-export-&lt;UTC yyyyMMddHHmmss&gt;.zip</c>, without the slug, which the CLI would need another
/// request for.
/// </remarks>
internal static class ExportFileName
{
    /// <summary>The extension of an archive.</summary>
    public const string Extension = ".zip";

    /// <summary>The name of the archive when no <c>-o</c> names a file.</summary>
    /// <param name="suggested">The name the server suggested, or <see langword="null"/>.</param>
    /// <param name="now">The current instant.</param>
    /// <returns>The suggested name when it is safe, else <c>kyberware-export-&lt;UTC yyyyMMddHHmmss&gt;.zip</c>.</returns>
    public static string Default(string? suggested, DateTimeOffset now) =>
        LocalFiles.SafeFileName(suggested, Extension)
        ?? "kyberware-export-" + now.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + Extension;

    /// <summary>The path the archive is saved to.</summary>
    /// <param name="option">The value of <c>-o</c>, or <see langword="null"/> when it was not given; not <c>-</c>.</param>
    /// <param name="suggested">The name the server suggested, or <see langword="null"/>.</param>
    /// <param name="now">The current instant.</param>
    /// <returns>
    /// <see cref="Default"/> without <c>-o</c>; the default name inside a directory that <c>-o</c> names
    /// (<see cref="NamesDirectory"/>); else <c>-o</c> as typed.
    /// </returns>
    public static string Target(string? option, string? suggested, DateTimeOffset now)
    {
        if (option is null)
        {
            return Default(suggested, now);
        }

        return NamesDirectory(option) ? Path.Combine(option, Default(suggested, now)) : option;
    }

    /// <summary>
    /// Whether <c>-o</c> names a directory to save in: an existing directory, or a path that ends with a
    /// directory separator (<c>/</c> everywhere, and <c>\</c> on Windows).
    /// </summary>
    /// <param name="option">The value of <c>-o</c>.</param>
    /// <returns><see langword="true"/> for a directory.</returns>
    public static bool NamesDirectory(string option)
    {
        ArgumentNullException.ThrowIfNull(option);

        return option.EndsWith(Path.DirectorySeparatorChar)
            || option.EndsWith(Path.AltDirectorySeparatorChar)
            || Directory.Exists(option);
    }
}
