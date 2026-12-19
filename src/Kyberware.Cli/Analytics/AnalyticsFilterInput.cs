namespace Kyberware.Cli.Analytics;

/// <summary>
/// The analytics filters as typed and checked, before the lookups (<see cref="AnalyticsOptions.ReadFilterInput"/>):
/// nothing here needed the server.
/// </summary>
/// <param name="Link">The value of <c>--link</c>, trimmed, or <see langword="null"/>.</param>
/// <param name="Domain">The value of <c>--domain</c>, trimmed, or <see langword="null"/>; only with <paramref name="Link"/>.</param>
/// <param name="Template">The value of <c>--template</c>, trimmed, or <see langword="null"/>.</param>
/// <param name="Country">The ISO 3166 alpha-2 code of <c>--country</c> in upper case, or <see langword="null"/>.</param>
/// <param name="Platform">The platform of <c>--platform</c> in lower case, or <see langword="null"/>.</param>
/// <param name="IncludeBots">Whether crawler and bot clicks count: <c>--include-bots</c>, or <c>--platform bot</c>.</param>
internal sealed record AnalyticsFilterInput(
    string? Link,
    string? Domain,
    string? Template,
    string? Country,
    string? Platform,
    bool IncludeBots)
{
    /// <summary>No filter at all.</summary>
    public static AnalyticsFilterInput None { get; } = new(null, null, null, null, null, IncludeBots: false);
}
