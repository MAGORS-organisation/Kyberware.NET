namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// The document <c>kyberware abuse release</c> writes in the JSON, YAML and CSV formats:
/// <c>{"link_id", "reason", "released"}</c>, also when the user answered no.
/// </summary>
/// <param name="LinkId">The link id, in its canonical decimal form.</param>
/// <param name="Reason">The reason, trimmed.</param>
/// <param name="Released">
/// <see langword="true"/> when the server answered (the link is out of quarantine now, whether or not it was
/// quarantined before); <see langword="false"/> when the question was declined.
/// </param>
internal sealed record ReleaseResult(string LinkId, string Reason, bool Released);
