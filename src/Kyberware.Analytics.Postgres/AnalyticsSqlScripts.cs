using System.Collections.Concurrent;
using System.Reflection;

namespace Kyberware.Analytics.Postgres;

/// <summary>
/// The SQL this module ships, embedded in the assembly.
/// </summary>
/// <remarks>
/// <para>
/// These are the parameterised statements that the rollup and retention services run. A rollup whose
/// maintenance SQL is buried in string constants is a rollup nobody will review.
/// </para>
/// <para>
/// The tables belong to the migrations (<c>KyberwareAnalyticsScripts</c> in <c>Kyberware.Persistence</c>), because the
/// role of the control plane may not create one.
/// </para>
/// </remarks>
public static class AnalyticsSqlScripts
{
    /// <summary>Recomputes hourly click buckets from <c>click_events</c>.</summary>
    public const string RefreshClickRollupHourly = "002_refresh_click_rollup_hourly.sql";

    /// <summary>Rolls hourly click buckets up into daily ones.</summary>
    public const string RefreshClickRollupDaily = "003_refresh_click_rollup_daily.sql";

    /// <summary>Recomputes hourly install and conversion buckets.</summary>
    public const string RefreshInstallRollupHourly = "004_refresh_install_rollup_hourly.sql";

    /// <summary>Rolls hourly install buckets up into daily ones.</summary>
    public const string RefreshInstallRollupDaily = "005_refresh_install_rollup_daily.sql";

    /// <summary>Recomputes the daily attribution-quality buckets behind the dashboard panel.</summary>
    public const string RefreshAttributionQualityDaily =
        "006_refresh_attribution_quality_daily.sql";

    /// <summary>Advances a rollup watermark.</summary>
    public const string UpsertRollupState = "007_upsert_rollup_state.sql";

    /// <summary>Lists the range partitions of a partitioned table with their upper bounds.</summary>
    public const string ListPartitions = "008_list_partitions.sql";

    /// <summary>Clears <c>ip_prefix</c> from raw events older than a cutoff.</summary>
    public const string AnonymiseIpPrefix = "009_anonymise_ip_prefix.sql";

    /// <summary>Deletes rollup rows older than a cutoff.</summary>
    public const string PruneRollups = "010_prune_rollups.sql";

    /// <summary>Records one execution of the retention job.</summary>
    public const string RecordRetentionRun = "011_record_retention_run.sql";

    /// <summary>Marks each domain with the hour of its first click.</summary>
    public const string MarkDomainFirstClicks = "012_mark_domain_first_clicks.sql";

    private const string ResourcePrefix = "Kyberware.Analytics.Postgres.Sql.";

    private static readonly ConcurrentDictionary<string, string> Cache =
        new(StringComparer.Ordinal);

    /// <summary>Reads one embedded script by file name.</summary>
    /// <param name="name">File name, for example <see cref="PruneRollups"/>.</param>
    /// <returns>The script text. Reads are cached, so a hot loop does not touch the manifest.</returns>
    /// <exception cref="InvalidOperationException">The script is not embedded in this assembly,
    /// which means the build lost its <c>Sql</c> folder.</exception>
    public static string Read(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return Cache.GetOrAdd(name, static key =>
        {
            Assembly assembly = typeof(AnalyticsSqlScripts).Assembly;
            string resource = ResourcePrefix + key;

            using Stream stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException(
                    $"Embedded analytics script '{resource}' is missing from {assembly.GetName().Name}.");

            using StreamReader reader = new(stream);
            return reader.ReadToEnd();
        });
    }
}
