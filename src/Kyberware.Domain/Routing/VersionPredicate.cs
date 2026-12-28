using Kyberware.Domain.Primitives;

namespace Kyberware.Domain.Routing;

/// <summary>Limits for a version. A version must agree with each limit that is there.</summary>
public sealed record VersionPredicate
{
    /// <summary>Equal to this version. A zero at the end does not count, so <c>18</c> is equal to <c>18.0</c>.</summary>
    public string? Eq { get; init; }

    /// <summary>Higher than this version.</summary>
    public string? Gt { get; init; }

    /// <summary>This version or a higher one.</summary>
    public string? Gte { get; init; }

    /// <summary>Lower than this version.</summary>
    public string? Lt { get; init; }

    /// <summary>This version or a lower one.</summary>
    public string? Lte { get; init; }

    /// <summary>
    /// True when at least one bound is set. A predicate without one matches every client, which is how
    /// <see cref="RoutingRuleValidator"/> recognises a condition that constrains nothing.
    /// </summary>
    internal bool HasBound =>
        Eq is not null || Gt is not null || Gte is not null || Lt is not null || Lte is not null;

    /// <summary>
    /// Evaluates the predicate against an observed version.
    /// </summary>
    /// <param name="actual">
    /// The version reported by the client, for example <c>"18.1.2"</c>. Missing components count as zero
    /// and a pre-release suffix is ignored (see <see cref="VersionComparer"/>).
    /// </param>
    /// <returns>
    /// <see langword="true"/> when every bound that is set holds. A predicate with no bounds at all matches
    /// anything, including a missing <paramref name="actual"/>; any predicate with at least one bound cannot
    /// be satisfied by a client whose version is unknown, so that case returns <see langword="false"/>.
    /// </returns>
    public bool Matches(string? actual)
    {
        if (!HasBound)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(actual))
        {
            return false;
        }

        if (Eq is not null && VersionComparer.Compare(actual, Eq) != 0)
        {
            return false;
        }

        if (Gt is not null && VersionComparer.Compare(actual, Gt) <= 0)
        {
            return false;
        }

        if (Gte is not null && VersionComparer.Compare(actual, Gte) < 0)
        {
            return false;
        }

        if (Lt is not null && VersionComparer.Compare(actual, Lt) >= 0)
        {
            return false;
        }

        if (Lte is not null && VersionComparer.Compare(actual, Lte) > 0)
        {
            return false;
        }

        return true;
    }
}
