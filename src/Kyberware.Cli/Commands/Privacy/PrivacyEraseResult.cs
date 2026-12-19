namespace Kyberware.Cli.Commands.Privacy;

/// <summary>
/// The document <c>kyberware privacy erase</c> writes in the JSON, YAML and CSV formats:
/// <c>{"install_id", "erased_installs", "erased_attributions", "erased_sdk_events", "erased"}</c>, also when the
/// user did not confirm.
/// </summary>
/// <param name="InstallId">The install id, as given (trimmed).</param>
/// <param name="ErasedInstalls">The install rows the server erased.</param>
/// <param name="ErasedAttributions">The attributions the server erased.</param>
/// <param name="ErasedSdkEvents">The SDK events the server erased.</param>
/// <param name="Erased">
/// <see langword="true"/> when the server answered, also with zero counts; <see langword="false"/> when the
/// confirmation was not given, so nothing was sent and every count is zero.
/// </param>
internal sealed record PrivacyEraseResult(string InstallId, int ErasedInstalls, int ErasedAttributions, int ErasedSdkEvents, bool Erased);
