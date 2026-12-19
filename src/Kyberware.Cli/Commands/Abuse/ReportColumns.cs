using System.Globalization;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// The columns of the abuse commands. Tables show a report by its short id and an excerpt of the reporter's
/// text; CSV carries the whole ids and times and the texts through <see cref="AbuseDisplay.CsvText"/>, and never
/// the result of a lookup, so scripts get the same columns every time. The CSV writer neutralizes every text cell
/// against spreadsheet formulas (<see cref="CsvWriter.NeutralizeCell"/>), these texts included.
/// </summary>
internal static class ReportColumns
{
    /// <summary>
    /// The table of <c>kyberware abuse reports</c>: <c>ID</c>, <c>Received</c>, <c>Link</c> (the short link,
    /// marked when quarantined, or the link id), <c>Reason</c>, <c>Status</c> and <c>Details</c>.
    /// </summary>
    /// <param name="zone">The time zone the receipt time is shown in.</param>
    /// <param name="links">The links that were looked up, by link id.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<AbuseReportDetailResponse>> Table(TimeZoneInfo zone, IReadOnlyDictionary<string, LinkResponse> links)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(links);

        return
        [
            new("ID", report => ShortId.Of(report.Id)),
            new("Received", report => DisplayFormat.Timestamp(report.CreatedAt, zone)),
            new("Link", report => AbuseDisplay.Link(report, links)),
            new("Reason", report => Shown(report.Reason)),
            new("Status", report => Shown(report.Status)),
            new("Details", report => AbuseDisplay.Excerpt(report.Details)),
        ];
    }

    /// <summary>
    /// The CSV columns of <c>kyberware abuse reports</c>:
    /// <c>id,link_id,reason,status,created_at,resolved_at,has_reporter_contact,details,resolution_note</c>.
    /// </summary>
    public static IReadOnlyList<Column<AbuseReportDetailResponse>> Csv { get; } =
    [
        new("id", Id),
        new("link_id", report => report.LinkId),
        new("reason", report => report.Reason),
        new("status", report => report.Status),
        new("created_at", report => DisplayFormat.Iso(report.CreatedAt)),
        new("resolved_at", ResolvedAt),
        new("has_reporter_contact", HasReporterContact),
        new("details", report => AbuseDisplay.CsvText(report.Details)),
        new("resolution_note", report => AbuseDisplay.CsvText(report.ResolutionNote)),
    ];

    /// <summary>
    /// The CSV columns of <c>kyberware abuse queue</c>:
    /// <c>id,workspace_id,link_id,reason,status,created_at,resolved_at,has_reporter_contact,details,resolution_note</c>.
    /// </summary>
    public static IReadOnlyList<Column<AbuseReportDetailResponse>> QueueCsv { get; } =
    [
        new("id", Id),
        new("workspace_id", report => report.TenantId.ToString("D", CultureInfo.InvariantCulture)),
        new("link_id", report => report.LinkId),
        new("reason", report => report.Reason),
        new("status", report => report.Status),
        new("created_at", report => DisplayFormat.Iso(report.CreatedAt)),
        new("resolved_at", ResolvedAt),
        new("has_reporter_contact", HasReporterContact),
        new("details", report => AbuseDisplay.CsvText(report.Details)),
        new("resolution_note", report => AbuseDisplay.CsvText(report.ResolutionNote)),
    ];

    /// <summary>
    /// The CSV columns of <c>kyberware abuse decide</c>, fixed, because two members of the result can be absent:
    /// <c>id,status,resolution_note,link_id,previous_status,recorded</c>.
    /// </summary>
    public static IReadOnlyList<Column<AbuseDecisionResult>> DecisionCsv { get; } =
    [
        new("id", result => result.Id.ToString("D", CultureInfo.InvariantCulture)),
        new("status", result => result.Status),
        new("resolution_note", result => AbuseDisplay.CsvText(result.ResolutionNote)),
        new("link_id", result => result.LinkId),
        new("previous_status", result => result.PreviousStatus),
        new("recorded", result => result.Recorded ? "true" : "false"),
    ];

    /// <summary>
    /// The table of <c>kyberware abuse queue</c>: <c>ID</c>, <c>Received</c>, <c>Workspace</c> (the slug, or the
    /// short id when the workspace list could not be read), <c>Link</c> (the link id: the API cannot read the links
    /// of other workspaces), <c>Reason</c>, <c>Status</c> and <c>Details</c>.
    /// </summary>
    /// <param name="zone">The time zone the receipt time is shown in.</param>
    /// <param name="slugs">The workspace slugs by id, or <see langword="null"/> when they could not be read.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<AbuseReportDetailResponse>> QueueTable(TimeZoneInfo zone, IReadOnlyDictionary<Guid, string>? slugs)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("ID", report => ShortId.Of(report.Id)),
            new("Received", report => DisplayFormat.Timestamp(report.CreatedAt, zone)),
            new("Workspace", report => AbuseDisplay.Workspace(report.TenantId, slugs)),
            new("Link", report => Shown(report.LinkId)),
            new("Reason", report => Shown(report.Reason)),
            new("Status", report => Shown(report.Status)),
            new("Details", report => AbuseDisplay.Excerpt(report.Details)),
        ];
    }

    /// <summary>The whole id of a report.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The id in the <c>D</c> format.</returns>
    private static string Id(AbuseReportDetailResponse report) => report.Id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>When a report was closed, in ISO 8601; absent when it was not.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The time, or <see langword="null"/>.</returns>
    private static string? ResolvedAt(AbuseReportDetailResponse report) =>
        report.ResolvedAt is DateTimeOffset resolved ? DisplayFormat.Iso(resolved) : null;

    /// <summary>Whether the reporter left a contact address: <c>true</c> or <c>false</c>.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The value.</returns>
    private static string HasReporterContact(AbuseReportDetailResponse report) => report.HasReporterContact ? "true" : "false";

    /// <summary>A server value for a table cell, with nothing invisible left.</summary>
    /// <param name="value">The value as the server sent it.</param>
    /// <returns>The value made visible.</returns>
    private static string Shown(string? value) => TerminalText.Reveal(value ?? string.Empty);
}
