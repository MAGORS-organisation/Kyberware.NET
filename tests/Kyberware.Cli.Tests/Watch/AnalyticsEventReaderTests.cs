using System.Globalization;
using System.Text;

using Kyberware.Cli.Http;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Watch;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Tests.Watch;

public sealed class AnalyticsEventReaderTests
{
    private const string SnapshotData =
        """{"clicks":184,"installs":23,"attributed":20,"conversions":4,"conversion_rate":0.0217}""";

    [Fact]
    public async Task A_snapshot_and_a_heartbeat_are_read_in_order()
    {
        List<StreamEvent> events = await ReadAllAsync(
            "event: snapshot\ndata: " + SnapshotData + "\n\nevent: heartbeat\ndata: \n\n");

        Assert.Equal(2, events.Count);
        Assert.Equal(StreamEventKind.Snapshot, events[0].Kind);
        Assert.Equal(new FunnelSummary(184, 23, 20, 4, 0.0217m), events[0].Summary);
        Assert.Equal(new StreamEvent(StreamEventKind.Heartbeat, null), events[1]);
    }

    [Fact]
    public async Task Lines_may_end_with_cr_lf()
    {
        List<StreamEvent> events = await ReadAllAsync(
            "event: snapshot\r\ndata: " + SnapshotData + "\r\n\r\nevent: heartbeat\r\ndata: \r\n\r\n");

        Assert.Equal([StreamEventKind.Snapshot, StreamEventKind.Heartbeat], events.Select(item => item.Kind).ToArray());
        Assert.Equal(184, events[0].Summary!.Clicks);
    }

    [Fact]
    public async Task The_data_may_span_several_lines()
    {
        List<StreamEvent> events = await ReadAllAsync(
            "event: snapshot\ndata: {\"clicks\":7,\"installs\":3,\ndata: \"attributed\":2,\"conversions\":1,\"conversion_rate\":0.1429}\n\n");

        Assert.Equal(new FunnelSummary(7, 3, 2, 1, 0.1429m), Assert.Single(events).Summary);
    }

    [Fact]
    public async Task Comments_are_skipped_and_unknown_types_are_other_events()
    {
        List<StreamEvent> events = await ReadAllAsync(
            ": keep-alive\n\nevent: news\ndata: anything\n\nevent: snapshot\n: a comment inside an event\ndata: " + SnapshotData + "\n\n");

        Assert.Equal([StreamEventKind.Other, StreamEventKind.Snapshot], events.Select(item => item.Kind).ToArray());
        Assert.Null(events[0].Summary);
    }

    [Fact]
    public async Task An_event_without_a_type_is_another_event()
    {
        List<StreamEvent> events = await ReadAllAsync("data: hello\n\n");

        Assert.Equal(new StreamEvent(StreamEventKind.Other, null), Assert.Single(events));
    }

    [Fact]
    public async Task Ids_and_retry_fields_are_ignored()
    {
        List<StreamEvent> events = await ReadAllAsync("id: 7\nretry: 1000\nevent: heartbeat\ndata: \n\n");

        Assert.Equal(StreamEventKind.Heartbeat, Assert.Single(events).Kind);
    }

    [Theory]
    [InlineData("0.0217", "0.0217")]
    [InlineData("0.1240", "0.1240")]
    [InlineData("0", "0")]
    [InlineData("1.0000", "1.0000")]
    public async Task The_conversion_rate_keeps_its_scale(string sent, string read)
    {
        List<StreamEvent> events = await ReadAllAsync(
            "event: snapshot\ndata: {\"clicks\":1,\"installs\":0,\"attributed\":0,\"conversions\":0,\"conversion_rate\":" + sent + "}\n\n");

        Assert.Equal(read, Assert.Single(events).Summary!.ConversionRate.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_body_that_gives_one_byte_per_read_is_read_whole()
    {
        string body = "event: snapshot\ndata: " + SnapshotData + "\n\nevent: heartbeat\ndata: \n\n";
        using OneByteStream stream = new(Encoding.UTF8.GetBytes(body));

        List<StreamEvent> events = await ReadAllAsync(stream);

        Assert.Equal([StreamEventKind.Snapshot, StreamEventKind.Heartbeat], events.Select(item => item.Kind).ToArray());
        Assert.Equal(new FunnelSummary(184, 23, 20, 4, 0.0217m), events[0].Summary);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{\"clicks\":-1,\"installs\":0,\"attributed\":0,\"conversions\":0,\"conversion_rate\":0}")]
    [InlineData("{\"clicks\":1,\"installs\":-2,\"attributed\":0,\"conversions\":0,\"conversion_rate\":0}")]
    [InlineData("{\"clicks\":1,\"installs\":0,\"attributed\":-3,\"conversions\":0,\"conversion_rate\":0}")]
    [InlineData("{\"clicks\":1,\"installs\":0,\"attributed\":0,\"conversions\":-4,\"conversion_rate\":0}")]
    public async Task A_snapshot_that_is_not_the_expected_object_is_unreadable(string data)
    {
        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ReadAllAsync("event: snapshot\ndata: " + data + "\n\n"));

        AssertUnreadable(error);
    }

    [Fact]
    public async Task A_body_that_breaks_off_mid_event_propagates_the_failure()
    {
        byte[] partial = Encoding.UTF8.GetBytes("event: snapshot\ndata: {\"clicks\":1");
        using ScriptedBodyStream stream = new(partial, () => new IOException("The connection broke off."));

        IOException error = await Assert.ThrowsAsync<IOException>(() => ReadAllAsync(stream));

        Assert.Equal("The connection broke off.", error.Message);
    }

    [Fact]
    public async Task Cancellation_ends_the_reading()
    {
        using PushStream stream = new("event: heartbeat\ndata: \n\n");
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using IAsyncEnumerator<StreamEvent> events =
            AnalyticsEventReader.ReadAsync(stream, cancellation.Token).GetAsyncEnumerator(cancellation.Token);

        Assert.True(await events.MoveNextAsync());
        Task<bool> waiting = events.MoveNextAsync().AsTask();
        Assert.False(waiting.IsCompleted);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task An_endless_data_line_is_unreadable_once_more_than_64_kib_were_read()
    {
        using EndlessStream stream = new("event: snapshot\ndata: ", "a");

        CliException error = await Assert.ThrowsAsync<CliException>(() => ReadAllAsync(stream));

        AssertUnreadable(error);
        Assert.True(stream.BytesRead > EventSizeLimit.MaxEventBytes, "The limit was applied before 64 KiB were read.");
        Assert.True(stream.BytesRead < 4L * EventSizeLimit.MaxEventBytes, "The limit was applied far too late.");
    }

    [Fact]
    public async Task Lines_that_never_end_an_event_are_unreadable_once_more_than_64_kib_were_read()
    {
        using EndlessStream stream = new("event: snapshot\n", "data: x\n");

        CliException error = await Assert.ThrowsAsync<CliException>(() => ReadAllAsync(stream));

        AssertUnreadable(error);
        Assert.True(stream.BytesRead > EventSizeLimit.MaxEventBytes, "The limit was applied before 64 KiB were read.");
        Assert.True(stream.BytesRead < 4L * EventSizeLimit.MaxEventBytes, "The limit was applied far too late.");
    }

    [Fact]
    public async Task The_count_restarts_with_every_event()
    {
        StringBuilder body = new();
        for (int i = 0; i < 1000; i++)
        {
            // About 200 bytes per event: 200,000 bytes in all, far more than the limit of one event.
            body.Append("event: snapshot\n: ").Append('x', 100).Append("\ndata: ").Append(SnapshotData).Append("\n\n");
        }

        Assert.True(body.Length > 3 * EventSizeLimit.MaxEventBytes);

        List<StreamEvent> events = await ReadAllAsync(body.ToString());

        Assert.Equal(1000, events.Count);
        Assert.All(events, item => Assert.Equal(StreamEventKind.Snapshot, item.Kind));
    }

    [Fact]
    public void The_limit_of_one_event_is_64_kib()
    {
        Assert.Equal(65_536, EventSizeLimit.MaxEventBytes);
    }

    private static void AssertUnreadable(CliException error)
    {
        Assert.Equal("The server sent live statistics that this version of the Kyberware CLI cannot read.", error.Message);
        Assert.Equal(KyberwareApiClient.VersionHint, error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
    }

    private static async Task<List<StreamEvent>> ReadAllAsync(string body)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(body));
        return await ReadAllAsync(stream);
    }

    private static async Task<List<StreamEvent>> ReadAllAsync(Stream stream)
    {
        List<StreamEvent> events = [];
        await foreach (StreamEvent item in AnalyticsEventReader.ReadAsync(stream, TestContext.Current.CancellationToken))
        {
            events.Add(item);
        }

        return events;
    }

    /// <summary>A body that gives one byte per read.</summary>
    private sealed class OneByteStream(byte[] content) : MemoryStream(content)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 1));

        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 1)]);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            base.ReadAsync(buffer, offset, Math.Min(count, 1), cancellationToken);
    }
}
