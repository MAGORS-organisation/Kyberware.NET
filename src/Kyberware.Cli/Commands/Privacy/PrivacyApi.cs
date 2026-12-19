namespace Kyberware.Cli.Commands.Privacy;

/// <summary>The control-plane paths of the data protection requests.</summary>
internal static class PrivacyApi
{
    /// <summary>The install data of the caller's workspace, by install id.</summary>
    public const string Installs = "/api/v1/privacy/installs";

    /// <summary>
    /// The path that erases the installs, attributions and SDK events of one install id (<c>DELETE</c>; an owner key
    /// with <c>keys:write</c>). The id is one path segment, escaped with <see cref="Uri.EscapeDataString(string)"/>.
    /// </summary>
    /// <param name="installId">The install id, as the SDK reported it.</param>
    /// <returns>The path.</returns>
    public static string Install(string installId)
    {
        ArgumentException.ThrowIfNullOrEmpty(installId);
        return Installs + "/" + Uri.EscapeDataString(installId);
    }
}
