using Kyberware.Crypto;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The single composition entry point of the cryptography module.
/// </summary>
/// <remarks>
/// The namespace is <c>Microsoft.Extensions.DependencyInjection</c> rather than <c>Kyberware.Crypto</c>,
/// matching every other module in the solution, so that the composition roots of
/// <c>Kyberware.Edge</c> and <c>Kyberware.Control</c> can call <see cref="AddKyberwareCrypto"/> without a
/// module-specific <c>using</c> and stay purely declarative.
/// </remarks>
public static class CryptoServiceCollectionExtensions
{
    /// <summary>
    /// Registers every implementation of the <c>Kyberware.Domain.Crypto</c> abstractions plus the key
    /// ring, and binds <see cref="CryptoOptions"/> from the <c>Kyberware:Crypto</c> section.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>The same collection, so calls can be chained.</returns>
    /// <remarks>
    /// <para>
    /// Every seam is registered with <c>TryAdd</c>, so a host that wants a durable
    /// <see cref="ISigningKeyStore"/> or a Valkey backed <see cref="ITokenReplayGuard"/> registers
    /// it before this call and keeps it. The primitives themselves are unconditional: a deployment
    /// that replaced the slug permutation would be issuing slugs that the rest of the engine
    /// cannot reverse.
    /// </para>
    /// <para>
    /// Options are validated at startup, not at first use. A mistyped algorithm or an unparseable
    /// key becomes a refusal to start with a named diagnostic, rather than an exception on the
    /// first request that happens to need signing.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static IServiceCollection AddKyberwareCrypto(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        IConfigurationSection section = configuration.GetSection(CryptoOptions.SectionName);

        services.AddOptions<CryptoOptions>()
            .Bind(section)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<CryptoOptions>, CryptoOptionsValidator>());
        services.AddSingleton<IValidateOptions<CryptoOptions>>(
            new ConfiguredKeysValidator(section.GetSection(nameof(CryptoOptions.Keys))));

        services.TryAddSingleton(TimeProvider.System);

        // --- Key ring and signing ------------------------------------------
        services.TryAddSingleton<ISigningKeyStore, ConfigurationSigningKeyStore>();
        services.TryAddSingleton<IKeyRing, KeyRing>();

        // Transient factories rather than singletons: the ring swaps its snapshot on rotation, so
        // a captured signer would keep signing with a key that is no longer current.
        services.TryAddTransient(static sp => sp.GetRequiredService<IKeyRing>().CurrentSigner);
        services.TryAddTransient(static sp => sp.GetRequiredService<IKeyRing>().Verifier);

        // --- Tokens ------------------------------------------------------------------
        services.TryAddSingleton<ITokenReplayGuard>(static sp => new InMemoryTokenReplayGuard(
            sp.GetRequiredService<IOptions<CryptoOptions>>().Value.ReplayGuardCapacity,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<InMemoryTokenReplayGuard>>()));

        services.TryAddSingleton<SignedTokenCodec>();

        // --- Slugs ------------------------------------------------------------------
        services.TryAddSingleton<IFeistelPermutation>(static sp =>
        {
            CryptoOptions options = sp.GetRequiredService<IOptions<CryptoOptions>>().Value;

            return new FeistelPermutation(
                CryptoKeyDerivation.Derive(options.MasterSecret, options.SlugSecret, CryptoKeyDerivation.SlugLabel),
                FeistelPermutation.SlugBits,
                options.SlugFeistelRounds);
        });

        services.TryAddSingleton<ISlugGenerator, SlugGenerator>();

        // --- Click identifiers -------------------------------------------------------
        services.TryAddSingleton<IClickIdCodec>(static sp =>
        {
            CryptoOptions options = sp.GetRequiredService<IOptions<CryptoOptions>>().Value;

            return new ClickIdCodec(
                CryptoKeyDerivation.Derive(options.MasterSecret, options.ClickIdSecret, CryptoKeyDerivation.ClickIdPermutationLabel),
                CryptoKeyDerivation.Derive(options.MasterSecret, options.ClickIdSecret, CryptoKeyDerivation.ClickIdMacLabel),
                options.SlugFeistelRounds);
        });

        // --- Privacy --------------------------------------------------------------------------
        services.TryAddSingleton<IIpHasher>(static sp =>
        {
            CryptoOptions options = sp.GetRequiredService<IOptions<CryptoOptions>>().Value;

            return new IpHasher(
                CryptoKeyDerivation.Derive(options.MasterSecret, options.IpHashSecret, CryptoKeyDerivation.IpHashLabel),
                TimeSpan.FromHours(options.IpSaltRotationHours));
        });

        // --- Credentials ----------------------------------------------------------------------
        services.TryAddSingleton(static sp =>
            new Argon2PasswordHasher(sp.GetRequiredService<IOptions<CryptoOptions>>().Value.Argon2));

        services.TryAddSingleton<ApiKeyHasher>();

        services.TryAddSingleton(static sp =>
        {
            CryptoOptions options = sp.GetRequiredService<IOptions<CryptoOptions>>().Value;

            return new ClaimCodeGenerator(
                CryptoKeyDerivation.Derive(options.MasterSecret, options.ClaimCodeSecret, CryptoKeyDerivation.ClaimCodeLabel));
        });

        return services;
    }
}
