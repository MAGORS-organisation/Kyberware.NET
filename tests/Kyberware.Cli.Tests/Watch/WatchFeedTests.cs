using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Overview;
using Kyberware.Cli.Watch;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Watch;

public sealed class WatchFeedTests
{
    private static readonly DateTimeOffset ReceivedAt = new(2026, 12, 5, 20, 14, 5, TimeSpan.Zero);

    private const string FullJson =
        """{"received_at":"2026-12-05T20:14:05+00:00","changed":true,"window_seconds":60,"clicks":184,"installs":23,"attributed":20,"conversions":4,"conversion_rate":0.0217,"active_webhooks":1,"deliveries_read":100,"deliveries_delivered":96,"deliveries_retrying":3,"deliveries_waiting":0,"deliveries_failed":0,"deliveries_given_up":1,"new_abuse_reports":0}""";

    private const string CsvHeader =
        "received_at,changed,window_seconds,clicks,installs,attributed,conversions,conversion_rate,active_webhooks,deliveries_read,deliveries_delivered,deliveries_retrying,deliveries_waiting,deliveries_failed,deliveries_given_up,new_abuse_reports";

    [Fact]
    public void A_json_record_is_one_line_with_the_fields_in_order()
    {
        using RecordingWriter writer = new();
        WatchFeed feed = new(writer, OutputFormat.Json, terminalCsv: false);

        feed.Start();
        feed.Write(FullRecord());

        Assert.Equal([FullJson + "\n"], writer.Writes.ToArray());
        Assert.Equal(1, writer.Flushes);
    }

    [Fact]
    public void Absent_values_are_left_out_of_json()
    {
        using RecordingWriter writer = new();
        WatchFeed feed = new(writer, OutputFormat.Json, terminalCsv: false);

        feed.Write(BareRecord(changed: false));

        Assert.Equal(
            """{"received_at":"2026-12-05T20:14:05+00:00","changed":false,"window_seconds":60,"clicks":184,"installs":23,"attributed":20,"conversions":4,"conversion_rate":0.0217}""" + "\n",
            writer.Text);
    }

    [Fact]
    public void Every_yaml_record_is_a_document_of_its_own()
    {
        using RecordingWriter writer = new();
        WatchFeed feed = new(writer, OutputFormat.Yaml, terminalCsv: false);

        feed.Write(BareRecord(changed: true));
        feed.Write(BareRecord(changed: false));

        Assert.Equal("---\n" + YamlDocument("true") + "---\n" + YamlDocument("false"), writer.Text);
        Assert.Equal(2, writer.Flushes);
    }

    [Fact]
    public void The_csv_header_is_written_once_also_without_records()
    {
        using RecordingWriter writer = new();
        WatchFeed feed = new(writer, OutputFormat.Csv, terminalCsv: false);

        feed.Start();

        Assert.Equal(CsvHeader + "\r\n", writer.Text);
        Assert.Equal(1, writer.Flushes);
    }

    [Fact]
    public void Csv_rows_follow_the_header_in_its_order()
    {
        using RecordingWriter writer = new();
        WatchFeed feed = new(writer, OutputFormat.Csv, terminalCsv: false);

        feed.Start();
        feed.Write(FullRecord());
        feed.Write(BareRecord(changed: false));

        Assert.Equal(
            CsvHeader + "\r\n"
                + "2026-12-05T20:14:05.0000000+00:00,true,60,184,23,20,4,0.0217,1,100,96,3,0,0,1,0\r\n"
                + "2026-12-05T20:14:05.0000000+00:00,false,60,184,23,20,4,0.0217,,,,,,,,\r\n",
            writer.Text);
        Assert.Equal(3, writer.Flushes);
    }

    [Fact]
    public void Csv_on_a_terminal_passes_every_field_through_the_terminal_rule()
    {
        using RecordingWriter writer = new();
        WatchFeed feed = new(writer, OutputFormat.Csv, terminalCsv: true);

        feed.Start();
        feed.Write(FullRecord());

        Assert.Equal(
            CsvHeader + "\r\n" + "2026-12-05T20:14:05.0000000+00:00,true,60,184,23,20,4,0.0217,1,100,96,3,0,0,1,0\r\n",
            writer.Text);
    }

    [Fact]
    public void Csv_on_a_terminal_leaves_absent_counts_empty_and_numbers_times_and_booleans_unchanged()
    {
        using RecordingWriter writer = new();
        WatchFeed feed = new(writer, OutputFormat.Csv, terminalCsv: true);

        feed.Start();
        feed.Write(BareRecord(changed: false));

        Assert.Equal(
            CsvHeader + "\r\n" + "2026-12-05T20:14:05.0000000+00:00,false,60,184,23,20,4,0.0217,,,,,,,,\r\n",
            writer.Text);
    }

    [Fact]
    public void The_table_format_is_no_feed()
    {
        using RecordingWriter writer = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => new WatchFeed(writer, OutputFormat.Table, terminalCsv: false));
    }

    [Theory]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public void A_failed_write_is_e8(string format)
    {
        using RecordingWriter writer = new() { Failure = () => new IOException("Broken pipe.") };
        WatchFeed feed = new(writer, Enum.Parse<OutputFormat>(format, ignoreCase: true), terminalCsv: false);

        CliException error = Assert.Throws<CliException>(() => feed.Write(FullRecord()));

        Assert.Equal("Cannot write the feed to standard output: Broken pipe.", error.Message);
        Assert.Equal("Check that the program or file that receives the feed is still there.", error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.IsType<IOException>(error.InnerException);
    }

    [Fact]
    public void A_failed_flush_at_the_end_is_ignored()
    {
        using RecordingWriter writer = new();
        WatchFeed feed = new(writer, OutputFormat.Json, terminalCsv: false);
        writer.Dispose();

        feed.TryFlush();
    }

    [Fact]
    public void A_record_carries_the_latest_background_values()
    {
        WatchState state = new();
        state.ApplyEvent(WatchTestData.Snapshot(), ReceivedAt);
        state.ApplyWebhooks(WatchTestData.Read<IReadOnlyList<WebhookResponse>>(
        [
            WatchTestData.Webhook(WatchTestData.WebhookId),
            WatchTestData.Webhook(WatchTestData.OtherWebhookId, active: false),
        ]));
        state.ApplyDeliveries(WatchTestData.Read<IReadOnlyList<WebhookDeliveryResponse>>(
        [
            WatchTestData.Delivery(1, "delivered", ReceivedAt),
            WatchTestData.Delivery(2, "pending", ReceivedAt, lastError: "refused"),
            WatchTestData.Delivery(3, "pending", ReceivedAt),
            WatchTestData.Delivery(4, "failed", ReceivedAt),
            WatchTestData.Delivery(5, "dead", ReceivedAt),
            WatchTestData.Delivery(6, "dead", ReceivedAt, webhook: WatchTestData.OtherWebhookId),
        ]));
        state.ApplyAbuseReports(OverviewTestData.ReportList(200));

        WatchRecord record = WatchRecord.From(WatchTestData.Snapshot(), ReceivedAt, state, WatchTestData.Settings(panel: false));

        Assert.Equal(
            BareRecord(changed: true) with
            {
                ActiveWebhooks = 1,
                DeliveriesRead = 6,
                DeliveriesDelivered = 1,
                DeliveriesRetrying = 1,
                DeliveriesWaiting = 1,
                DeliveriesFailed = 1,
                DeliveriesGivenUp = 1,
                NewAbuseReports = 200,
            },
            record);
    }

    [Fact]
    public void A_heartbeat_repeats_the_latest_numbers_unchanged()
    {
        WatchState state = new();
        state.ApplyEvent(WatchTestData.Snapshot(), ReceivedAt);
        state.ApplyEvent(WatchTestData.Heartbeat(), ReceivedAt + TimeSpan.FromSeconds(5));

        WatchRecord record = WatchRecord.From(
            WatchTestData.Heartbeat(),
            ReceivedAt + TimeSpan.FromSeconds(5),
            state,
            WatchTestData.Settings(panel: false, window: TimeSpan.FromMinutes(15)));

        Assert.False(record.Changed);
        Assert.Equal(184, record.Clicks);
        Assert.Equal(900, record.WindowSeconds);
        Assert.Equal(ReceivedAt + TimeSpan.FromSeconds(5), record.ReceivedAt);
    }

    [Fact]
    public void Background_values_that_were_not_read_are_absent()
    {
        WatchState state = new();
        state.ApplyEvent(WatchTestData.Snapshot(), ReceivedAt);
        state.ApplyWebhooks(WatchTestData.Forbidden<IReadOnlyList<WebhookResponse>>());
        state.ApplyAbuseReports(WatchTestData.Failed<IReadOnlyList<AbuseReportDetailResponse>>());

        WatchRecord record = WatchRecord.From(WatchTestData.Snapshot(), ReceivedAt, state, WatchTestData.Settings(panel: false));

        Assert.Equal(BareRecord(changed: true), record);
    }

    [Fact]
    public void Webhooks_without_deliveries_count_active_webhooks_only()
    {
        WatchState state = new();
        state.ApplyEvent(WatchTestData.Snapshot(), ReceivedAt);
        state.ApplyWebhooks(WatchTestData.Read<IReadOnlyList<WebhookResponse>>([WatchTestData.Webhook(WatchTestData.WebhookId, active: false)]));

        WatchRecord record = WatchRecord.From(WatchTestData.Snapshot(), ReceivedAt, state, WatchTestData.Settings(panel: false));

        Assert.Equal(BareRecord(changed: true) with { ActiveWebhooks = 0 }, record);
    }

    [Fact]
    public void The_csv_header_names_the_json_fields()
    {
        Assert.Equal(CsvHeader.Split(','), WatchRecord.CsvHeader.ToArray());
    }

    private static string YamlDocument(string changed) =>
        "received_at: \"2026-12-05T20:14:05+00:00\"\n"
            + "changed: " + changed + "\n"
            + "window_seconds: 60\n"
            + "clicks: 184\n"
            + "installs: 23\n"
            + "attributed: 20\n"
            + "conversions: 4\n"
            + "conversion_rate: 0.0217\n";

    private static WatchRecord FullRecord() =>
        BareRecord(changed: true) with
        {
            ActiveWebhooks = 1,
            DeliveriesRead = 100,
            DeliveriesDelivered = 96,
            DeliveriesRetrying = 3,
            DeliveriesWaiting = 0,
            DeliveriesFailed = 0,
            DeliveriesGivenUp = 1,
            NewAbuseReports = 0,
        };

    private static WatchRecord BareRecord(bool changed) =>
        new()
        {
            ReceivedAt = ReceivedAt,
            Changed = changed,
            WindowSeconds = 60,
            Clicks = 184,
            Installs = 23,
            Attributed = 20,
            Conversions = 4,
            ConversionRate = 0.0217m,
        };
}
