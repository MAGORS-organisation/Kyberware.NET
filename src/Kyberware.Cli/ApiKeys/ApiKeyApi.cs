using System.Globalization;

using Kyberware.Cli.Commands;

namespace Kyberware.Cli.ApiKeys;

/// <summary>The control-plane paths of the workspace's API keys. Key ids are written in the <c>D</c> format.</summary>
internal static class ApiKeyApi
{
    /// <summary>
    /// <c>GET</c> lists the API keys (newest first, expired ones included, revoked ones only with
    /// <see cref="IncludeRevoked"/>); <c>POST</c> creates one. The same path as
    /// <see cref="AuthCommands.ApiKeysPath"/>.
    /// </summary>
    public const string ApiKeys = AuthCommands.ApiKeysPath;

    /// <summary>The query parameter that adds revoked keys to the list: <c>include_revoked=true</c>.</summary>
    public const string IncludeRevoked = "include_revoked";

    /// <summary>The path of one API key: <c>DELETE</c> revokes it.</summary>
    /// <param name="id">The key id.</param>
    /// <returns>The path.</returns>
    public static string ApiKey(Guid id) => ApiKeys + "/" + id.ToString("D", CultureInfo.InvariantCulture);
}
