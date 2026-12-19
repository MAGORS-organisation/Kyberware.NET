using System.Globalization;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The raw entries of a profile's sign-in in a credential store (the head and chunks 1 to 8 that exist), taken
/// before a sign-in overwrites them, so a failed sign-in can put them back.
/// </summary>
/// <param name="Entries">The entries by name, with their values.</param>
/// <remarks><see cref="ToString"/> never shows a value: the chunks hold tokens.</remarks>
internal sealed record OidcStoreSnapshot(IReadOnlyList<KeyValuePair<string, string>> Entries)
{
    /// <summary>Describes the snapshot without its values.</summary>
    /// <returns>The number of entries.</returns>
    public override string ToString() =>
        "OidcStoreSnapshot { Entries = " + Entries.Count.ToString(CultureInfo.InvariantCulture) + " }";
}
