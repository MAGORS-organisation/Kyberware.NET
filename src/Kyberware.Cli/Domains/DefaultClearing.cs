namespace Kyberware.Cli.Domains;

/// <summary>
/// What <see cref="DomainOperations.ClearOtherDefaultsAsync"/> did to the other domains marked default.
/// </summary>
/// <param name="Cleared">The hosts that are no longer marked default, in list order.</param>
/// <param name="Failed">
/// The hosts the server refused to change, each with the translated message of the refusal; they are
/// still marked default.
/// </param>
internal sealed record DefaultClearing(IReadOnlyList<string> Cleared, IReadOnlyList<(string Host, string Message)> Failed)
{
    /// <summary>Nothing was cleared and nothing failed.</summary>
    public static DefaultClearing None { get; } = new([], []);
}
