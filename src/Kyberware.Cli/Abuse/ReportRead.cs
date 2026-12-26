using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Abuse;

/// <summary>What <see cref="ReportReader.ReadAsync"/> read.</summary>
/// <param name="Reports">The reports of every status read, each once, oldest first (then by id).</param>
/// <param name="FullStatuses">
/// The statuses that have more than <paramref name="Limit"/> reports, in the order they were read: their newer reports
/// are missing here, because the server lists the oldest first.
/// </param>
/// <param name="Limit">The cap per status the reads asked for.</param>
internal sealed record ReportRead(IReadOnlyList<AbuseReportDetailResponse> Reports, IReadOnlyList<string> FullStatuses, int Limit);
