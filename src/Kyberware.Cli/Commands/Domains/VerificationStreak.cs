using System.Globalization;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// A check kind whose newest result is <c>failed</c> or <c>warning</c>, and how long it has been so:
/// the runs back from the newest one that have the same status for that kind.
/// </summary>
/// <param name="Kind">The check kind, for example <c>aasa</c>.</param>
/// <param name="Status">The status of the streak, <c>failed</c> or <c>warning</c>.</param>
/// <param name="Since">When the oldest run of the streak happened.</param>
/// <param name="Checks">How many runs the streak spans.</param>
/// <param name="AtLeast">
/// Whether the streak reaches back to the oldest run of the history that has the kind, so it may have
/// started earlier than the history shows.
/// </param>
internal sealed record VerificationStreak(string Kind, string Status, DateTimeOffset Since, int Checks, bool AtLeast)
{
    /// <summary>
    /// Finds the streaks of the runs, one per kind (in the order of <see cref="VerificationRun.Kinds"/>)
    /// whose newest status is <c>failed</c> or <c>warning</c>. Runs without a row of a kind are passed over.
    /// </summary>
    /// <param name="runs">The runs, newest first.</param>
    /// <returns>The streaks.</returns>
    public static List<VerificationStreak> Find(IReadOnlyList<VerificationRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);

        List<VerificationStreak> streaks = [];
        foreach (string kind in VerificationRun.Kinds)
        {
            List<(DateTimeOffset CheckedAt, string Status)> results = [];
            foreach (VerificationRun run in runs)
            {
                if (run.Find(kind) is { } record)
                {
                    results.Add((run.CheckedAt, DomainState.Normalize(record.Status ?? string.Empty)));
                }
            }

            if (results.Count == 0 || results[0].Status is not (DomainState.Failed or DomainState.Warning))
            {
                continue;
            }

            string status = results[0].Status;
            int checks = 0;
            DateTimeOffset since = results[0].CheckedAt;
            foreach ((DateTimeOffset checkedAt, string result) in results)
            {
                if (!string.Equals(result, status, StringComparison.Ordinal))
                {
                    break;
                }

                checks++;
                since = checkedAt;
            }

            streaks.Add(new VerificationStreak(kind, status, since, checks, AtLeast: checks == results.Count));
        }

        return streaks;
    }

    /// <summary>
    /// The warning of the streak: <c>&lt;Kind&gt; has failed in every check since &lt;time&gt; (&lt;n&gt; checks).</c>,
    /// or <c>… has had a warning in every check since …</c>; <c>since at least</c> when
    /// <see cref="AtLeast"/> is set.
    /// </summary>
    /// <param name="zone">The zone the time is shown in.</param>
    /// <returns>The sentence.</returns>
    public string Describe(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        string what = string.Equals(Status, DomainState.Failed, StringComparison.Ordinal) ? " has failed" : " has had a warning";
        string checks = Checks == 1 ? "1 check" : Checks.ToString(CultureInfo.InvariantCulture) + " checks";
        return DomainState.KindName(Kind) + what + " in every check since " + (AtLeast ? "at least " : string.Empty)
            + DisplayFormat.Timestamp(Since, zone) + " (" + checks + ").";
    }
}
