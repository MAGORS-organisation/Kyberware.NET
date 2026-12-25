using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Kyberware.Crypto;

/// <summary>
/// Refuses the start when a key under <c>Kyberware:Crypto:Keys</c> cannot be read.
/// </summary>
/// <remarks>
/// The configuration binder throws when it cannot convert a value. But for an entry of a list, it leaves the whole entry
/// out and says nothing. <see cref="CryptoOptionsValidator"/> gets the bound options and cannot see that a key is missing,
/// so this class reads each entry of the configuration again.
/// </remarks>
internal sealed class ConfiguredKeysValidator(IConfigurationSection keys) : IValidateOptions<CryptoOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, CryptoOptions options)
    {
        List<string> failures = [];

        foreach (IConfigurationSection entry in keys.GetChildren().Prepend(keys))
        {
            // The binder ignores a text here too. Its value stays out of the message, because it can be the private key.
            if (!string.IsNullOrEmpty(entry.Value) && !entry.GetChildren().Any())
            {
                failures.Add(
                    "'" + entry.Path + "' is a text, but a signing key has several settings. Set each of them with the index " +
                    "of the key, for example Kyberware:Crypto:Keys:0:Kid.");
            }
        }

        foreach (IConfigurationSection key in keys.GetChildren())
        {
            try
            {
                _ = key.Get<SigningKeyOptions>();
            }
            catch (InvalidOperationException e)
            {
                failures.Add(
                    "Kyberware:Crypto:Keys entry '" + key[nameof(SigningKeyOptions.Kid)] + "': " + e.Message +
                    " Write a time as 2027-01-15T12:00:00Z, and IsCurrent as true or false. In a Compose file, write a time " +
                    "in quotation marks: without them, Docker Compose changes it.");
            }
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
