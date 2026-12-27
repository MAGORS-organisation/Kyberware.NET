namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// The configuration the two hosts are started with under test.
/// </summary>
/// <remarks>
/// <para>
/// Written out in full rather than inherited from the shipped <c>appsettings.json</c>, so that a
/// test run does not depend on which file happened to be copied next to the test binary and so that
/// every value a test relies on is visible in one place. The values that differ from production are
/// listed with the reason, because "the test config turned that off" is otherwise the hardest kind
/// of false pass to find.
/// </para>
/// <para>
/// The master secret is a fixed string. Determinism is the point: the click identifier codec, the
/// slug permutation and the address hasher all derive from it, so a fixed secret is what lets a test
/// mint a click identifier in one process and decode it in another.
/// </para>
/// </remarks>
public static class KyberwareTestSettings
{
    /// <summary>
    /// The deployment-wide secret every derived key hangs off. Fixed so that the click identifier a
    /// test mints can be decoded by the host under test.
    /// </summary>
    public const string MasterSecret = "kyberware-integration-tests-master-secret-0123456789";

    /// <summary>Base settings shared by both hosts.</summary>
    /// <param name="postgres">Connection string for the test database.</param>
    /// <param name="valkey">Connection string for the L2 cache, or empty for L1 only.</param>
    /// <returns>A mutable dictionary the caller can add to.</returns>
    public static Dictionary<string, string?> Common(string postgres, string valkey)
    {
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["AllowedHosts"] = "*",
            ["ConnectionStrings:Postgres"] = postgres,
            ["ConnectionStrings:PostgresRead"] = string.Empty,
            ["ConnectionStrings:Valkey"] = valkey,
            ["ConnectionStrings:ClickHouse"] = string.Empty,

            ["Kyberware:Crypto:MasterSecret"] = MasterSecret,
            ["Kyberware:Crypto:SigningAlgorithm"] = "HS256",
            ["Kyberware:Crypto:HybridPqEnabled"] = "false",
            ["Kyberware:Crypto:SlugFeistelRounds"] = "4",
            ["Kyberware:Crypto:ApiKeyPrefix"] = "kyberware",

            // hash_only is the shipped default and would leave ip_prefix null everywhere. The
            // attribution and partition tests need the prefix to exist, and the consent gate still
            // has the final say on whether it is written.
            ["Kyberware:Privacy:IpStorage"] = "full",
            ["Kyberware:Privacy:ConsentMode"] = "aggregate_only",

            ["Kyberware:Telemetry:OtlpEndpoint"] = string.Empty,
            ["Kyberware:Telemetry:TraceSampleRatio"] = "0",

            ["Logging:LogLevel:Default"] = "Warning",
            ["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning",
            ["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"] = "Warning",
        };
    }

    /// <summary>Settings for the edge data plane.</summary>
    /// <param name="postgres">Connection string for the test database.</param>
    /// <param name="valkey">Connection string for the L2 cache, or empty for L1 only.</param>
    /// <returns>A mutable dictionary the caller can add to.</returns>
    public static Dictionary<string, string?> Edge(string postgres, string valkey)
    {
        Dictionary<string, string?> settings = Common(postgres, valkey);

        // No GeoIP database is shipped with the tests. country stays null, geo predicates fall
        // through to the default rule, and kyberware_geoip_available reports 0.
        settings["Kyberware:Edge:GeoIp:Provider"] = "None";
        settings["Kyberware:Edge:GeoIp:AutoUpdate"] = "false";

        // A closed test network has no reverse DNS, so confirming a crawler by PTR would turn every
        // recognised crawler into a spoof. The link preview crawlers exercised here publish no DNS
        // convention and are accepted without a lookup either way; this only keeps the search engines
        // out of a resolver timeout. The spoofed-crawler case belongs to the unit suite, where the
        // verifier is substituted.
        settings["Kyberware:Edge:BotDetection:ReverseDnsVerify"] = "false";

        settings["Kyberware:Edge:Interstitial:Enabled"] = "true";
        settings["Kyberware:Edge:Interstitial:Branding"] = "Tenant";

        settings["Kyberware:Edge:Cache:L1Seconds"] = "30";
        settings["Kyberware:Edge:Cache:L2Minutes"] = "10";
        settings["Kyberware:Edge:Cache:NegativeSeconds"] = "15";

        settings["Kyberware:Edge:Network:UseForwardedHeaders"] = "false";

        // The enumeration budget is per network prefix and every request from the test client shares
        // one, so the shipped burst of forty would shadow ban the suite partway through a run.
        // The mechanism itself is asserted in the security suite, where the budget is
        // the thing under test rather than an obstacle to it.
        settings["Kyberware:RateLimits:Edge:Enabled"] = "true";
        settings["Kyberware:RateLimits:Edge:Resolve:PermitsPerWindow"] = "1000000";
        settings["Kyberware:RateLimits:Edge:NotFound:TokensPerPeriod"] = "100000";
        settings["Kyberware:RateLimits:Edge:NotFound:Burst"] = "100000";
        settings["Kyberware:RateLimits:Edge:Qr:PermitsPerWindow"] = "100000";

        settings["Kyberware:Persistence:Fast:ApplicationName"] = "kyberware-edge-tests";
        settings["Kyberware:Persistence:Fast:MinPoolSize"] = "0";

        return settings;
    }

    /// <summary>Settings for the control plane.</summary>
    /// <param name="postgres">Connection string for the test database.</param>
    /// <param name="valkey">Connection string for the L2 cache, or empty for L1 only.</param>
    /// <returns>A mutable dictionary the caller can add to.</returns>
    public static Dictionary<string, string?> Control(string postgres, string valkey)
    {
        Dictionary<string, string?> settings = Common(postgres, valkey);

        settings["Kyberware:Control:PublicScheme"] = "https";
        settings["Kyberware:Control:NodeId"] = "0";

        // The scheduled workers would otherwise start fetching association files and rolling up
        // analytics against the test database while the tests are asserting on it.
        settings["Kyberware:Workers:Enabled"] = "false";

        settings["Kyberware:Analytics:Provider"] = "postgres";

        settings["Kyberware:Identity:EnableSdkKeys"] = "true";
        settings["Kyberware:Identity:SdkKeyName"] = "kybsdk";
        settings["Kyberware:Identity:CredentialCacheSeconds"] = "60";

        settings["Kyberware:Attribution:Strategies:0"] = "install_referrer";
        settings["Kyberware:Attribution:Strategies:1"] = "login";
        settings["Kyberware:Attribution:Strategies:2"] = "claim_code";
        settings["Kyberware:Attribution:Probabilistic:Enabled"] = "false";

        settings["Kyberware:Abuse:UrlHausEnabled"] = "false";

        // The replicas count the reports together in Valkey, and all tests use one Valkey and send no address.
        settings["Kyberware:Abuse:ReportsPerHourPerIp"] = "1000";

        settings["Kyberware:RateLimits:ReadPerMinute"] = "1000000";
        settings["Kyberware:RateLimits:WritePerMinute"] = "1000000";
        settings["Kyberware:RateLimits:LinkCreatePerMinute"] = "100000";
        settings["Kyberware:RateLimits:NewTenantLinkCreatePerMinute"] = "100000";
        settings["Kyberware:RateLimits:AuthAttemptsPerMinute"] = "10000";
        settings["Kyberware:RateLimits:AuthAttemptBurst"] = "10000";

        // Every request of a test host arrives without a remote address, so all SDK calls of a tenant
        // share one network partition. A test that is about the network limit sets its own value.
        settings["Kyberware:RateLimits:ResolvePerNetworkPerMinute"] = "1000000";
        settings["Kyberware:RateLimits:EventsPerNetworkPerMinute"] = "10000000";
        settings["Kyberware:RateLimits:LinkResolvePerNetworkPerMinute"] = "1000000";

        settings["Kyberware:Persistence:Fast:ApplicationName"] = "kyberware-control-tests";
        settings["Kyberware:Persistence:Fast:MinPoolSize"] = "0";

        return settings;
    }

    /// <summary>Switches one background worker of the control plane on. It starts without a delay.</summary>
    /// <param name="settings">The settings of the control plane.</param>
    /// <param name="worker">Name of the worker in <c>Kyberware:Workers</c>.</param>
    public static void RunOnly(Dictionary<string, string?> settings, string worker)
    {
        ArgumentNullException.ThrowIfNull(settings);

        settings["Kyberware:Workers:Enabled"] = "true";
        settings["Kyberware:Workers:StartupJitterSeconds"] = "0";

        foreach (string name in (string[])["DomainVerification", "Rollup", "Retention", "WebhookDispatch", "KeyRotation", "UrlReputation"])
        {
            settings["Kyberware:Workers:" + name + ":Enabled"] = name == worker ? "true" : "false";
        }
    }
}
