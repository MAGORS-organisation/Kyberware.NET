namespace Kyberware.Cli.Commands.Apps.SdkKeys;

/// <summary>
/// The document <c>kyberware apps sdk-keys revoke</c> writes in the JSON, YAML and CSV formats:
/// <c>{"id", "app_id", "prefix", "revoked"}</c>, also when the user kept the key.
/// </summary>
/// <param name="Id">The id of the SDK key.</param>
/// <param name="AppId">The id of the app the key belongs to.</param>
/// <param name="Prefix">The public prefix of the key.</param>
/// <param name="Revoked">
/// <see langword="true"/> when the key is revoked, also when it was revoked before;
/// <see langword="false"/> when the user kept it.
/// </param>
internal sealed record SdkKeyRevokeResult(Guid Id, Guid AppId, string Prefix, bool Revoked);
