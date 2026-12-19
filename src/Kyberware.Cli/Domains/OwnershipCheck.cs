using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Domains;

/// <summary>The outcome of <see cref="DomainVerifier.CheckOwnershipAsync"/>.</summary>
/// <param name="Verified">Whether the server found the DNS ownership record and switched the domain on.</param>
/// <param name="Domain">
/// The domain as read again after the record was found; else the domain the check started with.
/// </param>
/// <param name="Last">The answer of the last check, or <see langword="null"/> when none was made.</param>
/// <param name="Attempts">How many checks were made.</param>
/// <param name="TimedOut">Whether a wait ran out without the record being found.</param>
internal sealed record OwnershipCheck(
    bool Verified,
    DomainResponse Domain,
    DomainVerificationResponse? Last,
    int Attempts,
    bool TimedOut);
