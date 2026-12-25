using System.ComponentModel.DataAnnotations;

using Microsoft.Extensions.Options;

namespace Kyberware.Crypto;

/// <summary>
/// Cross field validation of <see cref="CryptoOptions"/>, run at startup alongside the data
/// annotations.
/// </summary>
/// <remarks>
/// Data annotations can say that a field is present and inside a range; they cannot say that the
/// configured algorithm has an implementation, that a post-quantum algorithm was actually enabled,
/// or that a configured key parses. Those are exactly the mistakes that would otherwise surface as
/// a failure to sign under load, long after the deployment looked healthy, so they are turned into
/// a refusal to start.
/// </remarks>
public sealed class CryptoOptionsValidator : IValidateOptions<CryptoOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, CryptoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];

        ValidateSigningAlgorithm(options, failures);
        ValidateAcceptedAlgorithms(options, failures);
        ValidateArgon2(options, failures);
        ValidateKeys(options, failures);

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateSigningAlgorithm(CryptoOptions options, List<string> failures)
    {
        if (!SigningKeyFactory.IsSupported(options.SigningAlgorithm))
        {
            failures.Add(
                "Kyberware:Crypto:SigningAlgorithm is '" + options.SigningAlgorithm +
                "', which this provider does not implement. Supported: " +
                string.Join(", ", SigningKeyFactory.SupportedAlgorithms) + ".");
            return;
        }

        if (SigningKeyFactory.IsPostQuantum(options.SigningAlgorithm) && !options.HybridPqEnabled)
        {
            failures.Add(
                "Kyberware:Crypto:SigningAlgorithm is '" + options.SigningAlgorithm +
                "', which is a post-quantum algorithm. Set Kyberware:Crypto:HybridPqEnabled to true to enable it; " +
                "post-quantum signing is off by default in this release on purpose.");
        }

        bool needsGeneratedKey = string.Equals(
            options.SigningAlgorithm,
            SignatureAlgorithms.SlhDsa128s,
            StringComparison.Ordinal);

        if (needsGeneratedKey && !HasConfiguredKeyFor(options, options.SigningAlgorithm))
        {
            failures.Add(
                "Kyberware:Crypto:SigningAlgorithm is 'SLHDSA128s', whose private key cannot be derived from the master " +
                "secret. Configure a generated key for it under Kyberware:Crypto:Keys.");
        }
    }

    private static void ValidateAcceptedAlgorithms(CryptoOptions options, List<string> failures)
    {
        foreach (string algorithm in options.AcceptedAlgorithms)
        {
            if (!SigningKeyFactory.IsSupported(algorithm))
            {
                failures.Add(
                    "Kyberware:Crypto:AcceptedAlgorithms contains '" + algorithm +
                    "', which this provider does not implement.");
            }
            else if (SigningKeyFactory.IsPostQuantum(algorithm) && !options.HybridPqEnabled)
            {
                failures.Add(
                    "Kyberware:Crypto:AcceptedAlgorithms contains the post-quantum algorithm '" + algorithm +
                    "' while Kyberware:Crypto:HybridPqEnabled is false.");
            }
        }
    }

    private static void ValidateArgon2(CryptoOptions options, List<string> failures)
    {
        List<ValidationResult> results = [];

        if (!Validator.TryValidateObject(options.Argon2, new ValidationContext(options.Argon2), results, validateAllProperties: true))
        {
            foreach (ValidationResult result in results)
            {
                failures.Add("Kyberware:Crypto:Argon2 " + (result.ErrorMessage ?? "is invalid."));
            }
        }
    }

    private static void ValidateKeys(CryptoOptions options, List<string> failures)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);

        foreach (SigningKeyOptions key in options.Keys)
        {
            List<ValidationResult> results = [];

            if (!Validator.TryValidateObject(key, new ValidationContext(key), results, validateAllProperties: true))
            {
                foreach (ValidationResult result in results)
                {
                    failures.Add("Kyberware:Crypto:Keys entry '" + key.Kid + "': " + (result.ErrorMessage ?? "is invalid."));
                }

                continue;
            }

            if (!seen.Add(key.Kid))
            {
                failures.Add("Kyberware:Crypto:Keys contains more than one key with kid '" + key.Kid + "'.");
                continue;
            }

            // Nothing uses a key with another purpose, and nothing would say so.
            if (key.Purpose is not (SigningKeyPurposes.Token or SigningKeyPurposes.Webhook
                or SigningKeyPurposes.ClickId or SigningKeyPurposes.Slug))
            {
                failures.Add(
                    "Kyberware:Crypto:Keys entry '" + key.Kid + "' has the unknown purpose '" + key.Purpose +
                    "'. Write webhook or token, in lower case.");
                continue;
            }

            if (!SigningKeyFactory.IsSupported(key.Algorithm))
            {
                failures.Add(
                    "Kyberware:Crypto:Keys entry '" + key.Kid + "' uses algorithm '" + key.Algorithm +
                    "', which this provider does not implement.");
                continue;
            }

            if (SigningKeyFactory.IsPostQuantum(key.Algorithm) && !options.HybridPqEnabled)
            {
                failures.Add(
                    "Kyberware:Crypto:Keys entry '" + key.Kid + "' uses the post-quantum algorithm '" + key.Algorithm +
                    "' while Kyberware:Crypto:HybridPqEnabled is false.");
                continue;
            }

            if (string.Equals(key.Purpose, SigningKeyPurposes.Webhook, StringComparison.Ordinal)
                && key.Algorithm is SignatureAlgorithms.Hs256 or SignatureAlgorithms.SlhDsa128s)
            {
                failures.Add(
                    "Kyberware:Crypto:Keys entry '" + key.Kid + "' signs webhooks with '" + key.Algorithm +
                    "', which a receiver cannot check: HS256 has no public key to publish, and an SLHDSA128s signature " +
                    "is longer than the header that common web servers accept. Use Ed25519. MLDSA65 and Ed25519+MLDSA65 " +
                    "also need Kyberware:Crypto:HybridPqEnabled = true.");
                continue;
            }

            if (key.NotBefore is not null && key.NotAfter is not null && key.NotAfter <= key.NotBefore)
            {
                failures.Add("Kyberware:Crypto:Keys entry '" + key.Kid + "' has NotAfter at or before NotBefore.");
                continue;
            }

            // Parsing here rather than at first use turns a mistyped key into a failed start with
            // a named diagnostic, instead of an exception on the first request that needs it.
            try
            {
                _ = SigningKeyFactory.FromOptions(key);
            }
            catch (InvalidOperationException e)
            {
                failures.Add("Kyberware:Crypto:Keys entry '" + key.Kid + "': " + e.Message);
            }
        }
    }

    private static bool HasConfiguredKeyFor(CryptoOptions options, string algorithmId)
    {
        foreach (SigningKeyOptions key in options.Keys)
        {
            if (string.Equals(key.Algorithm, algorithmId, StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(key.PrivateKey))
            {
                return true;
            }
        }

        return false;
    }
}
