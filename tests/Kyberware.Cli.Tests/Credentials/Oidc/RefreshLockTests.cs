using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class RefreshLockTests
{
    [Fact]
    public async Task The_lock_file_is_in_the_locks_folder_of_the_configuration_directory_and_stays()
    {
        using ScratchDirectory scratch = new();

        using (await RefreshLock.AcquireAsync(scratch.ConfigDirectory, "acme", NoWait, TestContext.Current.CancellationToken))
        {
            Assert.True(File.Exists(Path.Combine(scratch.ConfigDirectory, "locks", "acme.oidc.lock")));
        }

        Assert.True(File.Exists(Path.Combine(scratch.ConfigDirectory, "locks", "acme.oidc.lock")));
    }

    [Fact]
    public async Task A_second_acquisition_waits_until_the_first_is_released()
    {
        using ScratchDirectory scratch = new();
        RefreshLock first = await RefreshLock.AcquireAsync(scratch.ConfigDirectory, "default", NoWait, TestContext.Current.CancellationToken);
        int waits = 0;

        Task Release(TimeSpan wait, CancellationToken cancellationToken)
        {
            Assert.Equal(OidcConstants.RefreshLockPoll, wait);
            if (++waits == 3)
            {
                first.Dispose();
            }

            return Task.CompletedTask;
        }

        using RefreshLock second = await RefreshLock.AcquireAsync(scratch.ConfigDirectory, "default", Release, TestContext.Current.CancellationToken);

        Assert.Equal(3, waits);
    }

    [Fact]
    public async Task Other_profiles_have_their_own_lock()
    {
        using ScratchDirectory scratch = new();
        using RefreshLock first = await RefreshLock.AcquireAsync(scratch.ConfigDirectory, "default", NoWait, TestContext.Current.CancellationToken);

        using RefreshLock other = await RefreshLock.AcquireAsync(scratch.ConfigDirectory, "acme", Refuse, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task After_1200_waits_of_100_ms_the_lock_gives_up_with_exit_code_1()
    {
        using ScratchDirectory scratch = new();
        using RefreshLock held = await RefreshLock.AcquireAsync(scratch.ConfigDirectory, "acme", NoWait, TestContext.Current.CancellationToken);
        List<TimeSpan> delays = [];

        CliException error = await Assert.ThrowsAsync<CliException>(() => RefreshLock.AcquireAsync(
            scratch.ConfigDirectory,
            "acme",
            (wait, _) =>
            {
                delays.Add(wait);
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal(
            "Another kyberware command is renewing the sign-in of profile acme and did not finish within 2 minutes.",
            error.Message);
        Assert.Equal("Try again.", error.Hint);
        Assert.Equal(1200, delays.Count);
        Assert.All(delays, delay => Assert.Equal(TimeSpan.FromMilliseconds(100), delay));
    }

    [Fact]
    public async Task A_cancelled_wait_ends_with_a_cancellation()
    {
        using ScratchDirectory scratch = new();
        using RefreshLock held = await RefreshLock.AcquireAsync(scratch.ConfigDirectory, "default", NoWait, TestContext.Current.CancellationToken);
        using CancellationTokenSource cancellation = new();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RefreshLock.AcquireAsync(
            scratch.ConfigDirectory,
            "default",
            async (_, token) =>
            {
                await cancellation.CancelAsync();
                token.ThrowIfCancellationRequested();
            },
            cancellation.Token));
    }

    private static Task NoWait(TimeSpan wait, CancellationToken cancellationToken) => Task.CompletedTask;

    private static Task Refuse(TimeSpan wait, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The lock of another profile waited.");
}
