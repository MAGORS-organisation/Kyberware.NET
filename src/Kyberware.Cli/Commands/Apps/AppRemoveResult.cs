namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// The document <c>kyberware apps remove</c> writes in the JSON, YAML and CSV formats:
/// <c>{"id", "platform", "bundle_id", "removed"}</c>, also when the user kept the app.
/// </summary>
/// <param name="Id">The id of the app.</param>
/// <param name="Platform">The platform of the app, as the server sent it.</param>
/// <param name="BundleId">The bundle id or package name of the app, as the server sent it.</param>
/// <param name="Removed">
/// <see langword="true"/> when the app was removed; <see langword="false"/> when the user kept it.
/// </param>
internal sealed record AppRemoveResult(Guid Id, string Platform, string BundleId, bool Removed);
