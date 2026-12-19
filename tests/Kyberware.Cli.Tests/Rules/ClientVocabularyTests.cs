using Kyberware.Cli.Rules;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

public sealed class ClientVocabularyTests
{
    [Fact]
    public void Platforms_are_the_names_the_routing_engine_compares()
    {
        Assert.Equal(["ios", "android", "desktop", "other", "unknown"], ClientVocabulary.Platforms.Select(platform => platform.Name));
        Assert.Equal("iPhone/iOS", ClientVocabulary.PlatformDisplay("IOS"));
        Assert.Equal("Android", ClientVocabulary.PlatformDisplay("android"));
        Assert.Equal("ios, android, desktop, other or unknown", ClientVocabulary.PlatformList);
    }

    [Fact]
    public void Channels_are_every_canonical_channel_name_of_the_server()
    {
        string[] serverNames = Enum.GetValues<ClientChannel>().Select(ChannelNames.From).Distinct().ToArray();

        Assert.Equal(serverNames.Order(StringComparer.Ordinal), ClientVocabulary.Channels.Select(channel => channel.Name).Order(StringComparer.Ordinal));
        Assert.Equal(14, ClientVocabulary.Channels.Count);
    }

    [Theory]
    [InlineData("unknown", "unknown channel")]
    [InlineData("browser", "browser")]
    [InlineData("crawler", "crawler")]
    [InlineData("in_app_fb", "Facebook in-app")]
    [InlineData("in_app_ig", "Instagram in-app")]
    [InlineData("in_app_tiktok", "TikTok in-app")]
    [InlineData("in_app_linkedin", "LinkedIn in-app")]
    [InlineData("in_app_snapchat", "Snapchat in-app")]
    [InlineData("in_app_x", "X in-app")]
    [InlineData("in_app_whatsapp", "WhatsApp in-app")]
    [InlineData("in_app_telegram", "Telegram in-app")]
    [InlineData("in_app_pinterest", "Pinterest in-app")]
    [InlineData("in_app_other", "other in-app browser")]
    [InlineData("app", "app (SDK)")]
    public void Every_channel_has_its_display_text(string name, string display)
    {
        Assert.Equal(display, ClientVocabulary.ChannelDisplay(name));
        Assert.True(ClientVocabulary.IsChannel(name));
        Assert.Equal(name, ClientVocabulary.ChannelName(" " + name.ToUpperInvariant() + " "));
    }

    [Theory]
    [InlineData(" iOS ", true)]
    [InlineData("ANDROID", true)]
    [InlineData("iphone", false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    public void Platform_names_ignore_case_and_surrounding_spaces(string value, bool expected)
    {
        Assert.Equal(expected, ClientVocabulary.IsPlatform(value));
    }

    [Theory]
    [InlineData("instagram")]
    [InlineData("in-app-ig")]
    [InlineData("")]
    public void Other_channel_names_are_not_channels(string value)
    {
        Assert.False(ClientVocabulary.IsChannel(value));
        Assert.Null(ClientVocabulary.ChannelDisplay(value));
    }

    [Fact]
    public void Channel_list_names_every_channel_in_order()
    {
        Assert.Equal(
            "unknown, browser, crawler, in_app_fb, in_app_ig, in_app_tiktok, in_app_linkedin, in_app_snapchat, in_app_x, "
            + "in_app_whatsapp, in_app_telegram, in_app_pinterest, in_app_other, app",
            ClientVocabulary.ChannelList);
    }
}
