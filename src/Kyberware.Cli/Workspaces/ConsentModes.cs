using Kyberware.Cli.Output;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// The consent modes of a workspace, from the narrowest to the widest: <c>off</c>, <c>aggregate_only</c>
/// and <c>full</c>, with the one-line meaning the CLI shows next to each.
/// </summary>
/// <remarks>
/// The meanings say what the server stores: the mode limits the data of a click and the match of an install with a
/// click, and <c>off</c> also stops the data that apps send through the SDKs. A domain can only tighten the mode of its
/// workspace, so a domain whose own mode ranks below the workspace's keeps collecting less.
/// </remarks>
internal static class ConsentModes
{
    /// <summary>Clicks are counted without data about the visitor; nothing from the apps is stored.</summary>
    public const string Off = "off";

    /// <summary>Clicks are stored with general data and a hash of the IP address; no install is matched to a click.</summary>
    public const string AggregateOnly = "aggregate_only";

    /// <summary>Installs are matched to clicks for visitors who consent.</summary>
    public const string Full = "full";

    /// <summary>The three modes, from the narrowest to the widest.</summary>
    public static IReadOnlyList<string> All { get; } = [Off, AggregateOnly, Full];

    /// <summary>The meaning of a mode, ignoring case.</summary>
    /// <param name="mode">The mode, for example <c>full</c>.</param>
    /// <returns>The meaning, or <see langword="null"/> for a value the CLI does not know.</returns>
    public static string? Meaning(string mode)
    {
        ArgumentNullException.ThrowIfNull(mode);

        return Rank(mode) switch
        {
            0 => "clicks are counted without data about the visitor; nothing from your apps is stored",
            1 => "clicks are stored with country, device and a hash of the IP address; no install is matched to a click",
            2 => "installs are matched to clicks for visitors who consent (deferred deep linking)",
            _ => null,
        };
    }

    /// <summary>
    /// A mode as tables and detail blocks show it: <c>&lt;mode&gt; · &lt;meaning&gt;</c>, or a value the CLI
    /// does not know as it was sent, without a meaning.
    /// </summary>
    /// <param name="mode">The mode as the server sent it.</param>
    /// <returns>The text, with nothing invisible left (<see cref="TerminalText.Reveal"/>).</returns>
    public static string Describe(string mode)
    {
        ArgumentNullException.ThrowIfNull(mode);

        string shown = TerminalText.Reveal(mode);
        return Meaning(mode) is { } meaning ? shown + " · " + meaning : shown;
    }

    /// <summary>The rank of a mode, ignoring case: <c>off</c> 0, <c>aggregate_only</c> 1, <c>full</c> 2.</summary>
    /// <param name="mode">The mode, or <see langword="null"/>.</param>
    /// <returns>The rank, or <see langword="null"/> for <see langword="null"/> and for a value the CLI does not know.</returns>
    public static int? Rank(string? mode)
    {
        if (mode is null)
        {
            return null;
        }

        for (int rank = 0; rank < All.Count; rank++)
        {
            if (string.Equals(mode, All[rank], StringComparison.OrdinalIgnoreCase))
            {
                return rank;
            }
        }

        return null;
    }
}
