using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// The document <c>kyberware domains verify</c> writes in the JSON and YAML formats:
/// <c>{"domain_id", "host", "ok", "ownership"?, "association"?}</c>.
/// </summary>
/// <param name="DomainId">The id of the domain.</param>
/// <param name="Host">The host of the domain.</param>
/// <param name="Ok">Whether the command exits 0: the checks it ran passed (warnings are tolerated).</param>
/// <param name="Ownership">
/// The answer of the DNS ownership check, or <see langword="null"/> (left out) when it did not run.
/// </param>
/// <param name="Association">
/// The answer of the DNS, HTTPS and app association checks, or <see langword="null"/> (left out) when
/// they did not run.
/// </param>
internal sealed record DomainVerifyResult(
    Guid DomainId,
    string Host,
    bool Ok,
    DomainVerificationResponse? Ownership,
    DomainVerificationResponse? Association);
