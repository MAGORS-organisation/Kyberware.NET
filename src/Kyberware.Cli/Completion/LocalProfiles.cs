using Kyberware.Cli.Configuration;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Completion;

/// <summary>
/// The profiles of <c>config.json</c> for completion: read once per command tree, at most for
/// <see cref="ReadBudget"/>, and never anything else.
/// </summary>
/// <remarks>
/// A Tab must never hang or fail: a missing, corrupt or unreadable file, a cancelled or slow read all give no profiles,
/// and the shell simply offers none. Nothing is written, and no credential store is opened.
/// </remarks>
internal sealed class LocalProfiles
{
    /// <summary>The longest completion waits for <c>config.json</c>.</summary>
    public static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(1);

    /// <summary>Reads the configuration.</summary>
    private readonly Func<CancellationToken, Task<CliConfig>> _load;

    /// <summary>The longest <see cref="Read"/> waits for <see cref="_load"/>.</summary>
    private readonly TimeSpan _budget;

    /// <summary>Guards <see cref="_profiles"/>.</summary>
    private readonly Lock _gate = new();

    /// <summary>The result of the first <see cref="Read"/>, kept for later calls.</summary>
    private IReadOnlyList<LocalProfile>? _profiles;

    /// <summary>Creates the reader of the configuration directory of an environment.</summary>
    /// <param name="environment">The environment that names the configuration directory.</param>
    public LocalProfiles(CliEnvironment environment)
        : this(LoaderFor(environment), ReadBudget)
    {
    }

    /// <summary>Creates a reader with another loader and budget, for tests.</summary>
    /// <param name="load">Reads the configuration; it gets a token that is cancelled after the budget.</param>
    /// <param name="budget">The longest <see cref="Read"/> waits.</param>
    internal LocalProfiles(Func<CancellationToken, Task<CliConfig>> load, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(load);

        _load = load;
        _budget = budget;
    }

    /// <summary>
    /// The saved profiles in ordinal name order. The first call reads the configuration on a background thread and
    /// waits at most the budget; any failure (a corrupt or unreadable file, a cancellation, the budget running out)
    /// gives no profiles. The result is kept: later calls never read again.
    /// </summary>
    /// <returns>The profiles; empty when there are none or the file could not be read in time.</returns>
    public IReadOnlyList<LocalProfile> Read()
    {
        lock (_gate)
        {
            _profiles ??= Load();
            return _profiles;
        }
    }

    /// <summary>The loader of the real configuration file.</summary>
    /// <param name="environment">The environment that names the configuration directory.</param>
    /// <returns>A loader that reads <c>config.json</c> with <see cref="ConfigStore"/>.</returns>
    private static Func<CancellationToken, Task<CliConfig>> LoaderFor(CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return cancellationToken => new ConfigStore(environment).LoadAsync(cancellationToken);
    }

    /// <summary>The profiles of a configuration in ordinal name order.</summary>
    /// <param name="config">The configuration.</param>
    /// <returns>The profiles.</returns>
    private static List<LocalProfile> ProfilesOf(CliConfig config)
    {
        List<LocalProfile> profiles = [];
        foreach (KeyValuePair<string, ProfileSettings> profile in config.Profiles.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            string server = profile.Value.Server;
            if (server.EndsWith('/', StringComparison.Ordinal))
            {
                server = server[..^1];
            }

            profiles.Add(new LocalProfile(
                profile.Key,
                server,
                string.Equals(profile.Key, config.CurrentProfile, StringComparison.Ordinal)));
        }

        return profiles;
    }

    /// <summary>Reads the configuration once, within the budget.</summary>
    /// <returns>The profiles, or none after any failure.</returns>
    private List<LocalProfile> Load()
    {
        using CancellationTokenSource cancellation = new(_budget);
        CancellationToken token = cancellation.Token;
        try
        {
            // Everything that can fail runs inside the task, so every failure arrives here as one AggregateException.
            Task<List<LocalProfile>> reading = Task.Run(async () => ProfilesOf(await _load(token)), token);
            if (!reading.Wait(_budget))
            {
                // The read goes on in the background and is abandoned; observe any late fault so it never surfaces as unobserved.
                _ = reading.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                cancellation.Cancel();
                return [];
            }

            return reading.Result;
        }
        catch (AggregateException)
        {
            // The file is corrupt or unreadable (CliException), the read was cancelled, or the loader failed otherwise.
            return [];
        }
    }
}
