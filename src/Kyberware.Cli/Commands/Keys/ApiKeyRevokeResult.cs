namespace Kyberware.Cli.Commands.Keys;

/// <summary>
/// The document <c>kyberware keys revoke</c> writes in the JSON, YAML and CSV formats:
/// <c>{"id", "name", "prefix", "revoked"}</c>, also when the key was already revoked or the user kept it.
/// </summary>
/// <param name="Id">The id of the key.</param>
/// <param name="Name">The name of the key, as the server lists it.</param>
/// <param name="Prefix">The public prefix of the key.</param>
/// <param name="Revoked">
/// <see langword="true"/> when the key is revoked now, also when it already was; <see langword="false"/>
/// when the user kept it.
/// </param>
internal sealed record ApiKeyRevokeResult(Guid Id, string Name, string Prefix, bool Revoked);
