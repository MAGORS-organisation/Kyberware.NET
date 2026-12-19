using System.Globalization;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Stats;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsPlanTests
{
    private static readonly DateTimeOffset Now = StatsFixtures.Now;

    public static TheoryData<string> ZoneNames => ["UTC", "Bratislava", "NewYork", "Honolulu", "Auckland"];

    [Fact]
    public void A_period_within_the_raw_retention_is_counted_exactly()
    {
        TimeWindow window = new(Now - TimeSpan.FromDays(7), Now);

        StatsPlan plan = StatsPlan.For(window, Now, TimeZoneInfo.Utc);

        Assert.False(plan.UtcDays);
        Assert.False(plan.ShortOldPeriod);
        Assert.False(plan.EndsEarly);
        Assert.Equal(window, plan.Counted);
        Assert.Equal([window], plan.Parts);
    }

    [Fact]
    public void A_period_that_starts_exactly_30_days_ago_is_still_exact()
    {
        TimeWindow window = new(Now - TimeSpan.FromDays(30), Now);

        StatsPlan plan = StatsPlan.For(window, Now, StatsFixtures.Bratislava);

        Assert.False(plan.UtcDays);
        Assert.Equal(window, plan.Counted);
    }

    [Fact]
    public void A_fraction_of_a_second_in_the_clock_does_not_make_the_default_period_old()
    {
        DateTimeOffset now = Now.AddMilliseconds(250);
        TimeWindow window = new(now - TimeSpan.FromDays(30), now);

        StatsPlan plan = StatsPlan.For(window, now, StatsFixtures.Bratislava);

        Assert.False(plan.UtcDays);
        Assert.Equal(new TimeWindow(Now - TimeSpan.FromDays(30), Now), plan.Counted);
    }

    [Fact]
    public void Both_ends_are_truncated_to_whole_seconds()
    {
        TimeWindow window = new(new DateTimeOffset(2026, 11, 20, 10, 0, 0, 700, TimeSpan.Zero), Now.AddMilliseconds(900));

        StatsPlan plan = StatsPlan.For(window, Now, TimeZoneInfo.Utc);

        Assert.Equal(new TimeWindow(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero), Now), plan.Counted);
        Assert.Equal("2026-11-20T10:00:00Z", TimeWindow.Wire(plan.Parts[0].From));
    }

    [Fact]
    public void A_period_shorter_than_a_second_is_refused()
    {
        TimeWindow window = new(Now.AddMilliseconds(100), Now.AddMilliseconds(900));

        CliException error = Assert.Throws<CliException>(() => StatsPlan.Exact(window));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The period must start before it ends.", error.Message);
    }

    [Theory]
    [InlineData(11, 59, 59, 10)]
    [InlineData(12, 0, 0, 11)]
    [InlineData(18, 42, 13, 11)]
    [InlineData(0, 0, 1, 10)]
    public void A_boundary_that_is_not_local_midnight_rounds_to_the_nearest_utc_midnight(int hour, int minute, int second, int day)
    {
        DateTimeOffset boundary = new(2026, 9, 10, hour, minute, second, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2026, 9, day, 0, 0, 0, TimeSpan.Zero), StatsPlan.Day(boundary, TimeZoneInfo.Utc));
    }

    [Theory]
    [MemberData(nameof(ZoneNames))]
    public void A_local_midnight_keeps_its_date_in_every_zone(string zoneName)
    {
        TimeZoneInfo zone = ZoneOf(zoneName);
        foreach (DateTime date in new[] { new DateTime(2026, 9, 1), new DateTime(2026, 12, 1), new DateTime(2026, 3, 15), new DateTime(2026, 7, 1) })
        {
            DateTimeOffset midnight = new(date, zone.GetUtcOffset(date));

            Assert.Equal(new DateTimeOffset(date, TimeSpan.Zero), StatsPlan.Day(midnight, zone));
        }
    }

    [Fact]
    public void A_local_midnight_in_auckland_summer_is_not_rounded_to_the_day_before()
    {
        TimeZoneInfo auckland = StatsFixtures.Auckland;
        DateTimeOffset midnight = new(2026, 12, 1, 0, 0, 0, auckland.GetUtcOffset(new DateTime(2026, 12, 1)));

        Assert.Equal(TimeSpan.FromHours(13), midnight.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), StatsPlan.Day(midnight, auckland));
    }

    [Fact]
    public void Local_dates_in_bratislava_count_their_days_in_utc()
    {
        TimeZoneInfo zone = StatsFixtures.Bratislava;
        TimeWindow window = TimeWindow.Parse("2026-09-01", "2026-09-30", null, Now, zone);

        StatsPlan plan = StatsPlan.For(window, Now, zone);

        Assert.True(plan.UtcDays);
        Assert.Equal(new TimeWindow(Utc(2026, 9, 1), Utc(2026, 10, 1)), plan.Counted);
        Assert.Equal([plan.Counted], plan.Parts);
    }

    [Theory]
    [InlineData(0, 30, 4)]
    [InlineData(1, 30, 5)]
    public void An_old_period_that_reaches_today_is_split_at_the_newest_day_the_totals_cover(int hour, int minute, int splitDay)
    {
        DateTimeOffset now = new(2026, 12, 5, hour, minute, 0, TimeSpan.Zero);
        TimeWindow window = new(now - TimeSpan.FromDays(90), now);

        StatsPlan plan = StatsPlan.For(window, now, TimeZoneInfo.Utc);

        DateTimeOffset split = Utc(2026, 12, splitDay);
        Assert.Equal(split, StatsPlan.RecentDay(now));
        Assert.True(plan.UtcDays);
        Assert.Equal(new TimeWindow(Utc(2026, 9, 6), now), plan.Counted);
        Assert.Equal([new TimeWindow(Utc(2026, 9, 6), split), new TimeWindow(split, now)], plan.Parts);
    }

    [Fact]
    public void Last_90_days_ending_now_start_at_the_nearest_utc_midnight()
    {
        TimeWindow window = new(Now - TimeSpan.FromDays(90), Now);

        StatsPlan plan = StatsPlan.For(window, Now, StatsFixtures.Bratislava);

        Assert.Equal(new TimeWindow(Utc(2026, 9, 7), Now), plan.Counted);
        Assert.Equal([new TimeWindow(Utc(2026, 9, 7), Utc(2026, 12, 5)), new TimeWindow(Utc(2026, 12, 5), Now)], plan.Parts);
    }

    [Fact]
    public void An_old_period_that_ends_in_the_future_keeps_its_end()
    {
        TimeWindow window = new(Utc(2026, 9, 1), Utc(2026, 12, 20));

        StatsPlan plan = StatsPlan.For(window, Now, TimeZoneInfo.Utc);

        Assert.Equal([new TimeWindow(Utc(2026, 9, 1), Utc(2026, 12, 5)), new TimeWindow(Utc(2026, 12, 5), Utc(2026, 12, 20))], plan.Parts);
    }

    [Fact]
    public void An_old_period_that_ends_before_today_is_one_rounded_part()
    {
        TimeWindow window = new(new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 1, 15, 0, 0, TimeSpan.Zero));

        StatsPlan plan = StatsPlan.For(window, Now, TimeZoneInfo.Utc);

        Assert.True(plan.UtcDays);
        Assert.Equal(new TimeWindow(Utc(2026, 9, 1), Utc(2026, 10, 2)), plan.Counted);
        Assert.Single(plan.Parts);
    }

    [Fact]
    public void An_old_period_shorter_than_a_day_is_counted_exactly_and_marked()
    {
        TimeWindow window = new(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 1, 11, 0, 0, TimeSpan.Zero));

        StatsPlan plan = StatsPlan.For(window, Now, TimeZoneInfo.Utc);

        Assert.False(plan.UtcDays);
        Assert.True(plan.ShortOldPeriod);
        Assert.Equal(window, plan.Counted);
    }

    [Fact]
    public void Rounding_never_makes_a_period_longer_than_731_days()
    {
        TimeWindow window = new(new DateTimeOffset(2024, 12, 4, 11, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 5, 11, 0, 0, TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromDays(731), window.Length);

        StatsPlan plan = StatsPlan.For(window, Now, TimeZoneInfo.Utc);

        Assert.Equal(Utc(2024, 12, 5), plan.Counted.From);
        Assert.True(plan.Counted.Length <= TimeSpan.FromDays(731));
        Assert.Equal(Utc(2024, 12, 5), plan.Parts[0].From);
    }

    [Fact]
    public void An_export_is_never_split_and_ends_at_the_newest_day_the_totals_cover()
    {
        TimeWindow window = new(Now - TimeSpan.FromDays(90), Now);

        StatsPlan plan = StatsPlan.ForExport(window, Now, TimeZoneInfo.Utc);

        Assert.True(plan.EndsEarly);
        Assert.True(plan.UtcDays);
        Assert.Equal(new TimeWindow(Utc(2026, 9, 7), Utc(2026, 12, 5)), plan.Counted);
        Assert.Equal([plan.Counted], plan.Parts);
    }

    [Fact]
    public void An_export_of_an_old_period_that_ended_does_not_end_early()
    {
        TimeWindow window = new(Utc(2026, 9, 1), Utc(2026, 10, 1));

        StatsPlan plan = StatsPlan.ForExport(window, Now, TimeZoneInfo.Utc);

        Assert.False(plan.EndsEarly);
        Assert.Equal(window, plan.Counted);
    }

    [Fact]
    public void The_exact_plan_never_rounds()
    {
        TimeWindow window = new(Now - TimeSpan.FromDays(90), Now);

        StatsPlan plan = StatsPlan.Exact(window);

        Assert.False(plan.UtcDays);
        Assert.False(plan.ShortOldPeriod);
        Assert.Equal(window, plan.Counted);
        Assert.Equal([window], plan.Parts);
    }

    [Fact]
    public void The_comparison_period_of_the_default_summary_is_the_previous_30_days_in_whole_utc_days()
    {
        StatsPlan current = StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(30), Now), Now, StatsFixtures.Bratislava);

        StatsPlan previous = StatsPlan.Previous(current, Now);

        Assert.True(previous.UtcDays);
        Assert.Equal(new TimeWindow(Utc(2026, 10, 6), Utc(2026, 11, 5)), previous.Counted);
        Assert.Equal([previous.Counted], previous.Parts);
    }

    [Fact]
    public void A_recent_comparison_period_is_exact_and_adjacent()
    {
        StatsPlan current = StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(7), Now), Now, TimeZoneInfo.Utc);

        StatsPlan previous = StatsPlan.Previous(current, Now);

        Assert.False(previous.UtcDays);
        Assert.Equal(new TimeWindow(Now - TimeSpan.FromDays(14), Now - TimeSpan.FromDays(7)), previous.Counted);
    }

    [Fact]
    public void An_old_comparison_period_under_12_hours_is_exact_and_marked()
    {
        StatsPlan current = StatsPlan.For(
            new TimeWindow(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 1, 11, 0, 0, TimeSpan.Zero)),
            Now,
            TimeZoneInfo.Utc);

        StatsPlan previous = StatsPlan.Previous(current, Now);

        Assert.False(previous.UtcDays);
        Assert.True(previous.ShortOldPeriod);
        Assert.Equal(
            new TimeWindow(new DateTimeOffset(2026, 10, 1, 7, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero)),
            previous.Counted);
    }

    [Theory]
    [InlineData(11, 59, 59, 5)]
    [InlineData(12, 0, 0, 4)]
    public void The_length_of_an_old_comparison_period_rounds_to_whole_days(int hours, int minutes, int seconds, int fromDay)
    {
        DateTimeOffset start = Now - TimeSpan.FromDays(20);
        TimeSpan length = TimeSpan.FromDays(10) + new TimeSpan(hours, minutes, seconds);
        StatsPlan current = StatsPlan.For(new TimeWindow(start, start + length), Now, TimeZoneInfo.Utc);

        StatsPlan previous = StatsPlan.Previous(current, Now);

        Assert.False(current.UtcDays);
        Assert.True(previous.UtcDays);
        Assert.Equal(new TimeWindow(Utc(2026, 11, fromDay), Utc(2026, 11, 15)), previous.Counted);
    }

    [Fact]
    public void An_old_comparison_period_that_ends_after_the_newest_covered_day_is_split()
    {
        DateTimeOffset now = new(2026, 12, 5, 0, 30, 0, TimeSpan.Zero);
        StatsPlan current = StatsPlan.For(
            new TimeWindow(new DateTimeOffset(2026, 12, 5, 0, 10, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 5, 0, 10, 0, TimeSpan.Zero)),
            now,
            TimeZoneInfo.Utc);

        StatsPlan previous = StatsPlan.Previous(current, now);

        Assert.True(previous.UtcDays);
        Assert.Equal(new TimeWindow(Utc(2026, 11, 4), Utc(2026, 12, 5)), previous.Counted);
        Assert.Equal([new TimeWindow(Utc(2026, 11, 4), Utc(2026, 12, 4)), new TimeWindow(Utc(2026, 12, 4), Utc(2026, 12, 5))], previous.Parts);
    }

    [Fact]
    public void The_comparison_period_of_a_period_in_whole_days_ends_where_it_starts()
    {
        StatsPlan current = StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(90), Now), Now, StatsFixtures.Bratislava);

        StatsPlan previous = StatsPlan.Previous(current, Now);

        Assert.Equal(current.Counted.From, previous.Counted.To);
        Assert.Equal(new TimeWindow(Utc(2026, 6, 9), Utc(2026, 9, 7)), previous.Counted);
    }

    [Theory]
    [MemberData(nameof(ZoneNames))]
    public void The_comparison_period_never_overlaps_the_period(string zoneName)
    {
        TimeZoneInfo zone = ZoneOf(zoneName);
        DateTimeOffset[] clocks = [Now, new DateTimeOffset(2026, 12, 5, 0, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 7, 1, 23, 59, 59, TimeSpan.Zero)];
        TimeSpan[] lengths =
        [
            TimeSpan.FromHours(2), TimeSpan.FromHours(11), TimeSpan.FromHours(13), TimeSpan.FromDays(1), TimeSpan.FromDays(7),
            TimeSpan.FromDays(30), TimeSpan.FromDays(90) + TimeSpan.FromHours(5), TimeSpan.FromDays(365), TimeSpan.FromDays(731),
        ];
        foreach (DateTimeOffset now in clocks)
        {
            foreach (TimeSpan length in lengths)
            {
                for (int back = 0; back <= 400; back += 23)
                {
                    DateTimeOffset end = now - TimeSpan.FromDays(back) - TimeSpan.FromHours(back % 24);
                    TimeWindow window = new(end - length, end);
                    StatsPlan current = StatsPlan.For(window, now, zone);
                    StatsPlan previous = StatsPlan.Previous(current, now);

                    Assert.True(previous.Counted.To <= current.Counted.From, string.Create(CultureInfo.InvariantCulture, $"Overlap for {window} at {now:O} in {zone.Id}."));
                    Assert.True(previous.Counted.From < previous.Counted.To, string.Create(CultureInfo.InvariantCulture, $"Empty comparison period for {window} in {zone.Id}."));
                    AssertCovers(current);
                    AssertCovers(previous);
                }

                // Local dates, as --from and --to give them.
                DateTime day = TimeZoneInfo.ConvertTime(now, zone).Date.AddDays(-60);
                DateTimeOffset localFrom = new(day, zone.GetUtcOffset(day));
                DateTimeOffset localTo = new(day.AddDays(10), zone.GetUtcOffset(day.AddDays(10)));
                StatsPlan dates = StatsPlan.For(new TimeWindow(localFrom, localTo), now, zone);
                Assert.True(StatsPlan.Previous(dates, now).Counted.To <= dates.Counted.From);
            }
        }
    }

    private static void AssertCovers(StatsPlan plan)
    {
        Assert.Equal(plan.Counted.From, plan.Parts[0].From);
        Assert.Equal(plan.Counted.To, plan.Parts[^1].To);
        for (int i = 1; i < plan.Parts.Count; i++)
        {
            Assert.Equal(plan.Parts[i - 1].To, plan.Parts[i].From);
        }

        Assert.All(plan.Parts, part => Assert.True(part.From < part.To));
    }

    private static DateTimeOffset Utc(int year, int month, int day) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);

    private static TimeZoneInfo ZoneOf(string name) => name switch
    {
        "Bratislava" => StatsFixtures.Bratislava,
        "NewYork" => StatsFixtures.NewYork,
        "Honolulu" => StatsFixtures.Honolulu,
        "Auckland" => StatsFixtures.Auckland,
        _ => TimeZoneInfo.Utc,
    };
}
