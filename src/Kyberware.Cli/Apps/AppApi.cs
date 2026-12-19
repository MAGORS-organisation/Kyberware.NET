using System.Globalization;

namespace Kyberware.Cli.Apps;

/// <summary>
/// The control-plane paths of the registered apps and their SDK keys. App ids and SDK key ids are
/// written in the <c>D</c> format.
/// </summary>
internal static class AppApi
{
    /// <summary><c>GET</c> lists the registered apps, by platform and then bundle id; <c>POST</c> registers one.</summary>
    public const string Apps = "/api/v1/apps";

    /// <summary>The path of one app: <c>GET</c>, <c>PATCH</c>, <c>DELETE</c>.</summary>
    /// <param name="id">The app id.</param>
    /// <returns>The path.</returns>
    public static string App(Guid id) => Apps + "/" + id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>
    /// The SDK keys of an app: <c>GET</c> lists them (revoked keys included, newest first), <c>POST</c>
    /// without a body creates one.
    /// </summary>
    /// <param name="appId">The app id.</param>
    /// <returns>The path.</returns>
    public static string SdkKeys(Guid appId) => App(appId) + "/sdk-keys";

    /// <summary>One SDK key of an app: <c>DELETE</c> revokes it.</summary>
    /// <param name="appId">The app id.</param>
    /// <param name="keyId">The SDK key id.</param>
    /// <returns>The path.</returns>
    public static string SdkKey(Guid appId, Guid keyId) =>
        SdkKeys(appId) + "/" + keyId.ToString("D", CultureInfo.InvariantCulture);
}
