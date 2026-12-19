using System.Globalization;

namespace Kyberware.Cli.Http;

/// <summary>
/// The <c>Idempotency-Key</c> values of the CLI's writes. Every logical request gets a new key; a
/// retry of the same request sends the key it was first sent with.
/// </summary>
internal static class IdempotencyKeys
{
    /// <summary>Creates a new key.</summary>
    /// <returns>A random GUID in the <c>D</c> format, for example <c>0f0e2a63-3c0b-4f3e-9b1e-6a0d1c2b3a4f</c>.</returns>
    public static string New() => Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);
}
