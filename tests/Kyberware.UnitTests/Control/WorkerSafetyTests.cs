using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Workers;
using Kyberware.Domain.Abuse;
using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The reputation worker withdraws links without a human. These tests pin the conditions under which it
/// is allowed to. <see cref="GeoIpDatabaseUpdaterTests"/> does the same for the GeoIP database.
/// </summary>
public sealed class WorkerSafetyTests
{
    [Theory]
    [InlineData(UrlSafetyLevel.Malicious, "urlhaus", true)]
    [InlineData(UrlSafetyLevel.Blocked, "blocklist", true)]
    [InlineData(UrlSafetyLevel.Suspicious, "urlhaus", false)]
    [InlineData(UrlSafetyLevel.Blocked, TargetUrlPolicy.AddressSource, false)]
    public void WarrantsQuarantine_OnlyAReputationVerdictWithdrawsALiveLink(
        UrlSafetyLevel level,
        string source,
        bool expected)
    {
        // A host that fails to resolve during the nightly pass is reported as Blocked by the address
        // check. That must be flagged, never turned into a quarantine of a link that is being used.
        UrlSafetyVerdict verdict = UrlSafetyVerdict.Reject(level, source, "reason");

        Assert.Equal(expected, UrlReputationWorker.WarrantsQuarantine(verdict));
    }

    [Fact]
    public void RecheckInterval_FollowsTheAbuseSetting_UnlessTheWorkerSetsItsOwn()
    {
        UrlReputationWorkerOptions worker = new();
        AbuseOptions abuse = new();

        Assert.Equal(TimeSpan.FromHours(24), UrlReputationWorker.IntervalOf(worker, abuse));

        abuse.RecheckIntervalHours = 6;

        Assert.Equal(TimeSpan.FromHours(6), UrlReputationWorker.IntervalOf(worker, abuse));

        worker.IntervalMinutes = 30;

        Assert.Equal(TimeSpan.FromMinutes(30), UrlReputationWorker.IntervalOf(worker, abuse));
    }

    [Theory]
    [InlineData(0, 2000)]
    [InlineData(1500, 2000)]
    [InlineData(2000, 2000)]
    public void WindowOffset_EverythingFitsInOnePass_StartsAtTheBeginning(int total, int limit)
    {
        Assert.Equal(0, UrlReputationWorker.WindowOffset(total, limit, pass: 12_345));
    }

    [Theory]
    [InlineData(5000, 2000)]
    [InlineData(7001, 2000)]
    [InlineData(9, 4)]
    public void WindowOffset_SuccessivePasses_ReachEveryLink(int total, int limit)
    {
        bool[] seen = new bool[total];

        // Starting anywhere: the pass ordinal comes from the clock, not from zero.
        for (long pass = 777; pass < 777 + total; pass++)
        {
            int offset = UrlReputationWorker.WindowOffset(total, limit, pass);

            Assert.InRange(offset, 0, total - 1);

            for (int i = offset; i < Math.Min(offset + limit, total); i++)
            {
                seen[i] = true;
            }
        }

        Assert.DoesNotContain(false, seen);
    }
}
