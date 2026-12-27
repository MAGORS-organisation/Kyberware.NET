namespace Kyberware.Control.Infrastructure;

/// <summary>How the control plane waits at its start for a database that is not ready.</summary>
/// <remarks>
/// With the bundled PostgreSQL of the Helm chart, the control plane of a new installation starts before its database and
/// before the migration. The bootstrap and the background workers ask the same question and wait the same time.
/// </remarks>
internal static class DatabaseWait
{
    /// <summary>
    /// Fails until PostgreSQL answers, the migration has created the tables, and the role may read them. It reads no row.
    /// </summary>
    internal const string Question = "SELECT 1 FROM tenants LIMIT 0";

    /// <summary>The longest wait between two tries, in seconds.</summary>
    private const int LongestSeconds = 30;

    /// <summary>The wait before the next try: 1, 2, 4, 8 and 16 seconds, and then the longest wait.</summary>
    /// <param name="waits">How many waits came before this one.</param>
    /// <returns>The length of the wait.</returns>
    internal static TimeSpan After(int waits) => TimeSpan.FromSeconds(Math.Min(LongestSeconds, 1 << Math.Min(waits, 5)));
}
