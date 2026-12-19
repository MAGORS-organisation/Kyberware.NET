namespace Kyberware.Cli.Domains;

/// <summary>Where a domain stands with the DNS ownership check (<see cref="DomainState.Ownership"/>).</summary>
internal enum OwnershipState
{
    /// <summary>The server does not ask for a DNS ownership record: the domain carries no TXT fields.</summary>
    NotRequired,

    /// <summary>The server asks for the DNS TXT record and has not seen it yet.</summary>
    Pending,

    /// <summary>The DNS TXT record was seen: <c>ownership_verified_at</c> is set.</summary>
    Verified,
}
