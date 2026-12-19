namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// The document <c>kyberware abuse decide</c> writes in the JSON, YAML and CSV formats:
/// <c>{"id", "status", "resolution_note", "link_id"?, "previous_status"?, "recorded"}</c>.
/// </summary>
/// <param name="Id">The report id.</param>
/// <param name="Status">The decision, the report's status now.</param>
/// <param name="ResolutionNote">The statement of reasons, trimmed.</param>
/// <param name="LinkId">The reported link, when the report was read (a short form was looked up); else absent.</param>
/// <param name="PreviousStatus">The status the report had, when it was read; else absent.</param>
/// <param name="Recorded">
/// <see langword="true"/> when the decision was sent; <see langword="false"/> when the report already had this
/// status and note, so nothing was sent.
/// </param>
internal sealed record AbuseDecisionResult(Guid Id, string Status, string ResolutionNote, string? LinkId, string? PreviousStatus, bool Recorded);
