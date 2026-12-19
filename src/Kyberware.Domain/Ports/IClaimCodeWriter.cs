using Kyberware.Domain.Entities;

namespace Kyberware.Domain.Ports;

/// <summary>
/// Writes issued claim codes to storage so they can be redeemed by the SDK upon install.
/// </summary>
public interface IClaimCodeWriter
{
    /// <summary>Writes an issued claim code record, unless the tenant already holds the same code live.</summary>
    /// <param name="record">The record to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see langword="true"/> when the record was stored: as a new row, or over a row with the same code
    /// that is already spent (consumed or expired). <see langword="false"/> when the tenant holds the same
    /// code for another click and that row is still live; nothing was written, and the caller must not show
    /// the code, because redeeming it would attribute the install to the other click.
    /// </returns>
    ValueTask<bool> TryWriteAsync(ClaimCodeRecord record, CancellationToken cancellationToken);
}
