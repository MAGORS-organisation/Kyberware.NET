namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// The document <c>kyberware domains remove</c> writes in the JSON, YAML and CSV formats:
/// <c>{"id", "host", "removed"}</c>, also when the user kept the domain.
/// </summary>
/// <param name="Id">The id of the domain.</param>
/// <param name="Host">The host of the domain.</param>
/// <param name="Removed">
/// <see langword="true"/> when the domain was removed; <see langword="false"/> when the user kept it.
/// </param>
internal sealed record DomainRemoveResult(Guid Id, string Host, bool Removed);
