namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// The document <c>kyberware webhooks remove</c> writes in the JSON, YAML and CSV formats:
/// <c>{"id", "url", "removed"}</c>, also when the webhook was already removed or the user kept it.
/// </summary>
/// <param name="Id">The id of the webhook.</param>
/// <param name="Url">The URL of the webhook, as the server sent it.</param>
/// <param name="Removed">
/// <see langword="true"/> when the webhook was removed now or before; <see langword="false"/> when the user kept it.
/// </param>
internal sealed record WebhookRemoveResult(Guid Id, string Url, bool Removed);
