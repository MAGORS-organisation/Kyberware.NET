using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Tests.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

public sealed class ClientDescriptionTests
{
    [Fact]
    public void A_full_client_lists_every_fact_in_order()
    {
        SimulateRequest request = new()
        {
            Platform = "ios",
            OsVersion = "18.0",
            Channel = "in_app_ig",
            Country = "SK",
            Language = "sk",
            Region = "Bratislava Region",
            AppVersion = "2.1",
            At = new DateTimeOffset(2026, 12, 24, 17, 0, 0, TimeSpan.Zero),
            ClickId = "abc",
        };

        string line = ClientDescription.Describe(request, FixedTimeProvider.CentralTestZone());

        Assert.Equal(
            "iOS · iOS 18.0 · Instagram in-app · SK · sk · Bratislava Region · app 2.1 · at 2026-12-24 18:00 · click id abc",
            line);
    }

    [Theory]
    [InlineData("android", "15", "Android · Android 15")]
    [InlineData("desktop", "11", "desktop · OS 11")]
    [InlineData("other", null, "other")]
    [InlineData("unknown", null, "unknown platform")]
    public void The_platform_names_the_operating_system_version(string platform, string? os, string expected)
    {
        Assert.Equal(expected, ClientDescription.Describe(new SimulateRequest { Platform = platform, OsVersion = os }, TimeZoneInfo.Utc));
    }

    [Fact]
    public void A_user_agent_alone_leaves_the_platform_to_the_server()
    {
        Assert.Equal(
            "platform from the user agent",
            ClientDescription.Describe(new SimulateRequest { UserAgent = "Mozilla/5.0 (iPhone)" }, TimeZoneInfo.Utc));
    }

    [Fact]
    public void An_empty_request_is_an_unknown_platform()
    {
        Assert.Equal("unknown platform", ClientDescription.Describe(new SimulateRequest(), TimeZoneInfo.Utc));
    }
}
