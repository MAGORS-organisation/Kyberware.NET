using Kyberware.Domain.Privacy;
using Kyberware.Edge.Resolution;

using Microsoft.AspNetCore.Http;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>What the consent parameters of a short link mean. <c>docs/api-stability.md</c> promises it from <c>1.0.0-b1</c>.</summary>
public sealed class ConsentSignalReaderTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("?dl_consent=all", null, true, true, "cmp")]
    [InlineData("?dl_consent=analytics", null, true, false, "cmp")]
    [InlineData("?dl_consent=none", null, false, false, "cmp")]
    [InlineData("?dl_consent=ALL", null, false, false, "cmp")]
    [InlineData("?dl_consent=yes", null, false, false, "cmp")]
    [InlineData("?dl_consent=", null, false, false, "cmp")]
    [InlineData("?gdpr=0", null, true, true, "tcf")]
    [InlineData("?gdpr=1", null, false, false, "tcf")]
    [InlineData("?gdpr=1&gdpr_consent=CPc7TgAPc7TgA", null, false, false, "tcf")]
    [InlineData("?gdpr=", null, false, false, "tcf")]
    [InlineData("?dl_consent=none&gdpr=0", null, false, false, "cmp")]
    [InlineData("?dl_consent=all&gdpr=1", null, true, true, "cmp")]
    [InlineData("?dl_consent=all", "1", false, false, "header")]
    [InlineData("?gdpr=0", "1", false, false, "header")]
    [InlineData("", "1", false, false, "header")]
    [InlineData("?dl_consent=all", "0", true, true, "cmp")]
    public void ASignal_IsWhatTheVisitorSaid_AndEachUnknownValueIsARefusal(
        string query, string? optOut, bool analytics, bool attribution, string source)
    {
        ConsentSignal? signal = Read(query, optOut);

        Assert.NotNull(signal);
        Assert.Equal((analytics, attribution, source, Now), (signal.Analytics, signal.Attribution, signal.Source, signal.Timestamp));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?utm_source=mail")]
    [InlineData("?gdpr_consent=CPc7TgAPc7TgA")]
    public void ARequestWithoutAParameter_SaysNothing(string query) => Assert.Null(Read(query, optOut: null));

    private static ConsentSignal? Read(string query, string? optOut)
    {
        DefaultHttpContext context = new();
        context.Request.QueryString = new QueryString(query);

        if (optOut is not null)
        {
            context.Request.Headers[ConsentSignalReader.GlobalPrivacyControlHeader] = optOut;
        }

        return ConsentSignalReader.Read(context.Request, Now);
    }
}
