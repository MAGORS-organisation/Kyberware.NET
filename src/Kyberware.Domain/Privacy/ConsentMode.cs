namespace Kyberware.Domain.Privacy;

/// <summary>
/// Operating mode of the tenant with respect to ePrivacy article 5(3) and the EDPB
/// guidelines 2/2023. The values are ordered from the most to the least
/// restrictive, which is what makes <c>min()</c> the correct way to combine a tenant mode with a
/// domain override.
/// </summary>
public enum ConsentMode
{
    /// <summary>
    /// No identifier is stored at all. A click event has no data about the visitor: no IP address in
    /// any form, no browser, device or country, and no click identifier. As the mode of a tenant, it also
    /// stops the data of the SDKs: no installation, no event and no attribution is stored.
    /// </summary>
    Off = 0,

    /// <summary>
    /// Default. The IP address is hashed immediately with the daily rotated salt and never stored
    /// raw; country, device class and OS family are kept. No installation is matched to a click. The
    /// data of the SDKs is stored, also which installation opened which short link (<c>direct_open</c>).
    /// </summary>
    AggregateOnly = 1,

    /// <summary>
    /// Click identifier linking, deferred matching, the probabilistic module and the truncated IP
    /// prefix. Legal basis is consent, so this mode only takes effect when the request carries a
    /// documented attribution consent signal.
    /// </summary>
    Full = 2,
}
