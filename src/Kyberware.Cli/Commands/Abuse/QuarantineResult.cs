namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// The document <c>kyberware abuse quarantine</c> writes in the JSON, YAML and CSV formats:
/// <c>{"link_id", "reason", "quarantined"}</c>, also when the user answered no.
/// </summary>
/// <param name="LinkId">The link id, in its canonical decimal form.</param>
/// <param name="Reason">The reason, trimmed.</param>
/// <param name="Quarantined">
/// <see langword="true"/> when the server answered (the link is quarantined now, whether or not it was before);
/// <see langword="false"/> when the question was declined.
/// </param>
internal sealed record QuarantineResult(string LinkId, string Reason, bool Quarantined);
