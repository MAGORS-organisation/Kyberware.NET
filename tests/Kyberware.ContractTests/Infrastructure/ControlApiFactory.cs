using Kyberware.Control.Configuration;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kyberware.ContractTests.Infrastructure;

/// <summary>
/// Boots the control plane in-process purely so that its published surface can be inspected.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here talks to PostgreSQL or to Valkey. The OpenAPI document, the problem type table and the
/// wire shapes are all decided at composition time, and <see cref="OpenApi.RefusalContractTests"/> sends
/// only requests that need no data. The connection string below is syntactically valid and
/// deliberately unroutable: it satisfies <c>AddKyberwarePersistence</c>, which refuses to register without
/// one, and any test that accidentally issued a query against it would fail loudly rather than silently
/// pass. One test uses it on purpose, for the answer of a control plane that lost its database.
/// </para>
/// <para>
/// The background workers are switched off. They are leader-elected against a PostgreSQL advisory
/// lock, and a contract test run should not spend its first ten seconds watching each of them fail to
/// take a lock on a database that is not there.
/// </para>
/// <para>
/// The entry point type parameter is <see cref="KyberwareControlOptions"/> rather than <c>Program</c>.
/// Both <c>Kyberware.Edge</c> and <c>Kyberware.Control</c> declare a global <c>Program</c> class for exactly this
/// purpose and this assembly references both, so the name is ambiguous here;
/// <see cref="WebApplicationFactory{TEntryPoint}"/> only ever uses the type to find its assembly.
/// </para>
/// </remarks>
public sealed class ControlApiFactory : WebApplicationFactory<KyberwareControlOptions>
{
    private static readonly Lock EnvironmentLock = new();

    /// <summary>Configuration the host needs in order to build, with no live dependency behind it.</summary>
    public static IReadOnlyDictionary<string, string?> Settings { get; } =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            // Parsed by Npgsql at registration, never opened by a contract test.
            ["ConnectionStrings:Postgres"] =
                "Host=127.0.0.1;Port=1;Database=kyberware_contract_tests;Username=kyberware;Password=kyberware;Timeout=1;Command Timeout=1",
            ["ConnectionStrings:Valkey"] = " ",

            // The one request that needs the database must not wait for the retries.
            ["Kyberware:Persistence:MaxRetryCount"] = "0",

            // All tests share one address, and each unreadable report counts.
            ["Kyberware:Abuse:ReportsPerHourPerIp"] = "1000",

            // Deterministic, and only ever used to derive keys whose public halves appear in the
            // published document. Not a secret: this host answers no authenticated request.
            ["Kyberware:Crypto:MasterSecret"] = "kyberware-contract-tests-master-secret-0000000000000000",

            ["Kyberware:Workers:Enabled"] = "false",
            ["Kyberware:Bootstrap:Enabled"] = "false",

            // The host's own start-up narration is not evidence of anything a contract test asserts,
            // and at the default level it buries the assertion message that is.
            ["Logging:LogLevel:Default"] = "Warning",
            ["Logging:LogLevel:Microsoft"] = "Warning",
        };

    /// <inheritdoc />
    protected override IHost CreateHost(IHostBuilder builder)
    {
        lock (EnvironmentLock)
        {
            Dictionary<string, string?> previous = new(StringComparer.Ordinal);

            try
            {
                foreach ((string key, string? value) in Settings)
                {
                    string envKey = key.Replace(":", "__", StringComparison.Ordinal);
                    previous.TryAdd(envKey, Environment.GetEnvironmentVariable(envKey));
                    Environment.SetEnvironmentVariable(envKey, value);
                }

                return base.CreateHost(builder);
            }
            finally
            {
                foreach ((string envKey, string? oldValue) in previous)
                {
                    Environment.SetEnvironmentVariable(envKey, oldValue);
                }
            }
        }
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.UseEnvironment(Environments.Development);
        builder.ConfigureAppConfiguration(
            (_, configuration) => configuration.AddInMemoryCollection(Settings));

        // The host's own start-up narration is not evidence of anything a contract test asserts, and
        // at the default level it buries the assertion message that is.
        builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
    }
}
