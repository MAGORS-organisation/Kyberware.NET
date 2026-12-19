using System.Diagnostics;

using Kyberware.Cli.Completion;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Completion;

public sealed class LocalProfilesTests
{
    [Fact]
    public void A_missing_file_gives_no_profiles()
    {
        using ScratchDirectory scratch = new();

        Assert.Empty(new LocalProfiles(scratch.CreateEnvironment()).Read());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"profiles\":{\"Bad Name\":{\"server\":\"https://x.example\"}}}")]
    [InlineData("{\"profiles\":{\"default\":{}}}")]
    [InlineData("[]")]
    public void A_corrupt_file_gives_no_profiles(string content)
    {
        using ScratchDirectory scratch = new();
        Directory.CreateDirectory(scratch.ConfigDirectory);
        File.WriteAllText(Path.Combine(scratch.ConfigDirectory, ConfigStore.FileName), content);

        Assert.Empty(new LocalProfiles(scratch.CreateEnvironment()).Read());
    }

    [Fact]
    public async Task The_profiles_come_in_ordinal_name_order_with_the_current_one_marked()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        CliConfig config = new() { CurrentProfile = "default" };
        config.Profiles["staging"] = new ProfileSettings { Server = "https://staging.example.test" };
        config.Profiles["default"] = new ProfileSettings { Server = "https://kyberware.example.com" };
        config.Profiles["a-b"] = new ProfileSettings { Server = "https://a.example.test" };
        config.Profiles["a_b"] = new ProfileSettings { Server = "https://b.example.test" };
        config.Profiles["1st"] = new ProfileSettings { Server = "https://c.example.test" };
        await store.SaveAsync(config, TestContext.Current.CancellationToken);

        IReadOnlyList<LocalProfile> profiles = new LocalProfiles(scratch.CreateEnvironment()).Read();

        Assert.Equal(["1st", "a-b", "a_b", "default", "staging"], profiles.Select(profile => profile.Name));
        Assert.Equal(new LocalProfile("default", "https://kyberware.example.com", Current: true), profiles[3]);
        Assert.Equal(new LocalProfile("staging", "https://staging.example.test", Current: false), profiles[4]);
    }

    [Fact]
    public void One_trailing_slash_is_removed_from_the_server()
    {
        CliConfig config = new();
        config.Profiles["default"] = new ProfileSettings { Server = "https://kyberware.example.com/" };
        config.Profiles["double"] = new ProfileSettings { Server = "https://kyberware.example.com//" };
        config.Profiles["path"] = new ProfileSettings { Server = "https://kyberware.example.com/kyberware" };
        LocalProfiles profiles = new(_ => Task.FromResult(config), LocalProfiles.ReadBudget);

        Assert.Equal(
            ["https://kyberware.example.com", "https://kyberware.example.com/", "https://kyberware.example.com/kyberware"],
            profiles.Read().Select(profile => profile.Server));
    }

    [Fact]
    public void A_loader_that_never_finishes_gives_no_profiles_within_the_budget()
    {
        TaskCompletionSource<CliConfig> never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LocalProfiles profiles = new(_ => never.Task, TimeSpan.FromMilliseconds(100));
        Stopwatch watch = Stopwatch.StartNew();

        IReadOnlyList<LocalProfile> result = profiles.Read();

        watch.Stop();
        Assert.Empty(result);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "Read waited for a loader that never finishes.");
        Assert.False(never.Task.IsCompleted);
    }

    [Fact]
    public void A_loader_that_is_cancelled_by_the_budget_gives_no_profiles()
    {
        LocalProfiles profiles = new(
            async cancellationToken =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new CliConfig();
            },
            TimeSpan.FromMilliseconds(100));

        Assert.Empty(profiles.Read());
    }

    [Fact]
    public void A_loader_that_throws_gives_no_profiles()
    {
        LocalProfiles throwing = new(_ => throw new InvalidOperationException("broken"), LocalProfiles.ReadBudget);
        LocalProfiles faulted = new(_ => Task.FromException<CliConfig>(new CliException("corrupt", ExitCodes.Usage)), LocalProfiles.ReadBudget);

        Assert.Empty(throwing.Read());
        Assert.Empty(faulted.Read());
    }

    [Fact]
    public void A_second_read_does_not_load_again()
    {
        int loads = 0;
        CliConfig config = new();
        config.Profiles["default"] = new ProfileSettings { Server = "https://kyberware.example.com" };
        LocalProfiles profiles = new(
            _ =>
            {
                Interlocked.Increment(ref loads);
                return Task.FromResult(config);
            },
            LocalProfiles.ReadBudget);

        IReadOnlyList<LocalProfile> first = profiles.Read();
        IReadOnlyList<LocalProfile> second = profiles.Read();

        Assert.Equal(1, loads);
        Assert.Same(first, second);
        Assert.Single(first);
    }

    [Fact]
    public void A_failed_read_is_kept_as_well()
    {
        int loads = 0;
        LocalProfiles profiles = new(
            _ =>
            {
                Interlocked.Increment(ref loads);
                throw new InvalidOperationException("broken");
            },
            LocalProfiles.ReadBudget);

        Assert.Empty(profiles.Read());
        Assert.Empty(profiles.Read());
        Assert.Equal(1, loads);
    }

    [Fact]
    public void The_budget_is_one_second() =>
        Assert.Equal(TimeSpan.FromSeconds(1), LocalProfiles.ReadBudget);
}
