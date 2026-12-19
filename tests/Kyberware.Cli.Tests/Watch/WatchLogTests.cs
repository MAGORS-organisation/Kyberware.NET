using System.Collections.Concurrent;
using System.Globalization;

using Kyberware.Cli.Watch;

namespace Kyberware.Cli.Tests.Watch;

public sealed class WatchLogTests
{
    [Fact]
    public void Before_hold_lines_and_notices_are_written_at_once()
    {
        List<string> verbose = [];
        List<string> notices = [];
        WatchLog log = new(verbose.Add, notices.Add);

        log.Verbose("GET /api/v1/tenants/me -> 200 (12 ms)");
        log.Notice("Waiting 2 seconds before trying again (the server's rate limit was reached).");

        Assert.Equal(["GET /api/v1/tenants/me -> 200 (12 ms)"], verbose.ToArray());
        Assert.Equal(["Waiting 2 seconds before trying again (the server's rate limit was reached)."], notices.ToArray());
        Assert.Empty(log.TakeVerbose());
        Assert.Null(log.TakeNotice());
    }

    [Fact]
    public void While_held_lines_and_notices_are_queued()
    {
        List<string> verbose = [];
        List<string> notices = [];
        WatchLog log = new(verbose.Add, notices.Add);
        log.Hold();

        log.Verbose("one");
        log.Verbose("two");
        log.Notice("first");
        log.Notice("second");

        Assert.Empty(verbose);
        Assert.Empty(notices);
        Assert.Equal(["one", "two"], log.TakeVerbose().ToArray());
        Assert.Empty(log.TakeVerbose());
        Assert.Equal("first", log.TakeNotice());
        Assert.Equal("second", log.TakeNotice());
        Assert.Null(log.TakeNotice());
    }

    [Fact]
    public void Release_writes_the_queued_lines_drops_the_notices_and_writes_later_lines_at_once()
    {
        List<string> verbose = [];
        List<string> notices = [];
        WatchLog log = new(verbose.Add, notices.Add);
        log.Hold();
        log.Verbose("one");
        log.Notice("an old wait");

        log.Release();
        log.Verbose("two");
        log.Notice("a new wait");

        Assert.Equal(["one", "two"], verbose.ToArray());
        Assert.Equal(["a new wait"], notices.ToArray());
        Assert.Null(log.TakeNotice());
    }

    [Fact]
    public void Beyond_200_lines_the_oldest_are_dropped_and_counted()
    {
        List<string> verbose = [];
        WatchLog log = new(verbose.Add, _ => { });
        log.Hold();

        for (int i = 1; i <= 201; i++)
        {
            log.Verbose(Line(i));
        }

        log.Release();

        Assert.Equal(201, verbose.Count);
        Assert.Equal("1 earlier line of --verbose was dropped.", verbose[0]);
        Assert.Equal(Enumerable.Range(2, 200).Select(Line).ToArray(), verbose.Skip(1).ToArray());
    }

    [Fact]
    public void The_dropped_count_names_every_dropped_line()
    {
        List<string> verbose = [];
        WatchLog log = new(verbose.Add, _ => { });
        log.Hold();

        for (int i = 1; i <= 250; i++)
        {
            log.Verbose(Line(i));
        }

        IReadOnlyList<string> taken = log.TakeVerbose();

        Assert.Equal(WatchLog.HeldLines + 1, taken.Count);
        Assert.Equal("50 earlier lines of --verbose were dropped.", taken[0]);
        Assert.Equal(Line(51), taken[1]);
        Assert.Equal(Line(250), taken[^1]);
        Assert.Empty(log.TakeVerbose());
    }

    [Fact]
    public async Task Concurrent_writers_lose_nothing()
    {
        ConcurrentQueue<string> verbose = new();
        WatchLog log = new(verbose.Enqueue, _ => { });
        log.Hold();

        Task[] writers =
        [
            .. Enumerable.Range(0, 4).Select(writer => Task.Run(
                () =>
                {
                    for (int i = 0; i < 40; i++)
                    {
                        log.Verbose(string.Create(CultureInfo.InvariantCulture, $"{writer}:{i}"));
                        log.Notice(string.Create(CultureInfo.InvariantCulture, $"notice {writer}:{i}"));
                    }
                },
                TestContext.Current.CancellationToken)),
        ];
        await Task.WhenAll(writers);

        List<string> notices = [];
        while (log.TakeNotice() is { } notice)
        {
            notices.Add(notice);
        }

        log.Release();

        Assert.Equal(160, verbose.Count);
        Assert.Equal(160, notices.Count);
        Assert.Equal(160, verbose.Distinct(StringComparer.Ordinal).Count());
        for (int writer = 0; writer < 4; writer++)
        {
            string prefix = string.Create(CultureInfo.InvariantCulture, $"{writer}:");
            string[] own = [.. verbose.Where(line => line.StartsWith(prefix, StringComparison.Ordinal))];
            Assert.Equal(
                Enumerable.Range(0, 40).Select(i => prefix + i.ToString(CultureInfo.InvariantCulture)).ToArray(),
                own);
        }
    }

    private static string Line(int number) =>
        string.Create(CultureInfo.InvariantCulture, $"GET /api/v1/abuse-reports?status=new&limit=200 -> 200 ({number} ms)");
}
