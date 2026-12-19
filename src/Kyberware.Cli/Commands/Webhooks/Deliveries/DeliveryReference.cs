using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// A <c>&lt;delivery&gt;</c> argument read without the server: a whole id, or the short form of one (at least
/// its last 8 hex digits). <see cref="DeliveryLookup"/> finds the delivery it names.
/// </summary>
/// <param name="IsShort">Whether the text is a short form rather than a whole id.</param>
/// <param name="Text">The text as typed, trimmed.</param>
/// <param name="Id">The id of a whole-id reference; <see langword="null"/> for a short form.</param>
internal sealed record DeliveryReference(bool IsShort, string Text, Guid? Id)
{
    /// <summary>Reads a reference before the profile is read, so a usage error needs no server.</summary>
    /// <param name="text">The text as typed, or <see langword="null"/>.</param>
    /// <returns>The reference.</returns>
    /// <exception cref="CliException">
    /// The text is empty, has too few hex digits for a short id, or is no delivery id (exit code
    /// <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static DeliveryReference Parse(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new CliException("Name the delivery by its id or the last 8 characters of its id.", ExitCodes.Usage);
        }

        if (Guid.TryParse(trimmed, out Guid id))
        {
            return new DeliveryReference(IsShort: false, trimmed, id);
        }

        if (ShortId.IsShortForm(trimmed))
        {
            return new DeliveryReference(IsShort: true, trimmed, null);
        }

        if (ShortId.IsTooShort(trimmed))
        {
            throw new CliException("Name the delivery by its id or at least the last 8 characters of it.", ExitCodes.Usage);
        }

        throw new CliException(
            "\"" + WebhookText.Echo(trimmed) + "\" is not a delivery id.",
            ExitCodes.Usage,
            "`kyberware webhooks deliveries list` shows the ids.");
    }
}
