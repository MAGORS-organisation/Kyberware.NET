using System.Globalization;

namespace Kyberware.Cli.Domains;

/// <summary>The control-plane paths of the domain commands; ids are formatted <c>D</c>.</summary>
internal static class DomainApi
{
    /// <summary><c>GET</c> lists the domains of the workspace (all of them, by host), <c>POST</c> adds one.</summary>
    public const string Domains = "/api/v1/domains";

    /// <summary>The path of one domain: <c>GET</c>, <c>PATCH</c>, <c>DELETE</c>.</summary>
    /// <param name="id">The domain id.</param>
    /// <returns>The path.</returns>
    public static string Domain(Guid id) => Domains + "/" + id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>
    /// The path that checks the DNS ownership record of a domain and switches the domain on when it
    /// matches (<c>POST</c>, no body).
    /// </summary>
    /// <param name="id">The domain id.</param>
    /// <returns>The path.</returns>
    public static string VerifyOwnership(Guid id) => Domain(id) + "/verify-ownership";

    /// <summary>
    /// The path that runs the DNS, HTTPS and app association checks of a domain and records them
    /// (<c>POST</c>, no body).
    /// </summary>
    /// <param name="id">The domain id.</param>
    /// <returns>The path.</returns>
    public static string Verify(Guid id) => Domain(id) + "/verify";

    /// <summary>The path of the recorded check results of a domain, newest first (<c>GET</c>, at most 50 rows).</summary>
    /// <param name="id">The domain id.</param>
    /// <returns>The path.</returns>
    public static string Verifications(Guid id) => Domain(id) + "/verifications";
}
