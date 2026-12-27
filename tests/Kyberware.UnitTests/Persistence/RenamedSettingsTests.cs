using Kyberware.Persistence.Fast.Configuration;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>An old name of a setting is not ignored without a message.</summary>
public sealed class RenamedSettingsTests
{
    private const string Old = "Kyberware:Edge:Interstitial:AutoRedirectMs";

    private const string New = "Kyberware:Edge:Interstitial:AutoRedirectMilliseconds";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1200")]
    [InlineData(" 1200 ")]
    public void AnOldName_WithoutAnEffect_IsIgnored(string? value)
    {
        IConfiguration configuration = Settings((Old, value), (New, "500"));

        Assert.Empty(RenamedSettings.Apply(configuration, new RenamedSetting(Old, New, "1200")));
        Assert.Equal("500", configuration[New]);
    }

    [Theory]
    [InlineData("1200")]
    [InlineData(null)]
    [InlineData("500")]
    public void AnOldName_FromBeforeTheStableInterface_StopsTheStart(string? current)
    {
        InvalidOperationException problem = Assert.Throws<InvalidOperationException>(() =>
            RenamedSettings.Apply(Settings((Old, "0"), (New, current)), new RenamedSetting(Old, New, "1200", Hint: "A hint.")));

        Assert.Equal($"{Old} has a new name since 1.0.0-b1: {New}. Give the new name the value of the old one. A hint.", problem.Message);
    }

    [Theory]
    [InlineData("true", "true")]
    [InlineData("True", " true")]
    public void BothNames_WithOneValue_ArePermitted(string old, string current)
    {
        // So an operator can go back to the previous release without a change of the configuration.
        IConfiguration configuration = Settings((Old, old), (New, current));

        Assert.Empty(RenamedSettings.Apply(configuration, new RenamedSetting(Old, New, "false")));
        Assert.Equal(current, configuration[New]);
    }

    [Theory]
    [InlineData("1200", "0")]
    [InlineData(null, "0")]
    [InlineData("0", "0")]
    public void ADeprecatedName_StillWorks_AndTheLogNamesIt(string? current, string expected)
    {
        IConfiguration configuration = Settings((Old, "0"), (New, current));
        Lines log = new();

        IReadOnlyList<RenamedSetting> used = RenamedSettings.Apply(configuration, new RenamedSetting(Old, New, "1200", StillWorks: true));
        RenamedSettings.Log(log, used);

        Assert.Equal(expected, configuration[New]);
        Assert.Equal([$"Warning 5906 The setting {Old} is deprecated. Use {New}. The old name works until the next major version."], log);
    }

    [Fact]
    public void ADeprecatedName_ThatDoesNotAgreeWithTheNewOne_StopsTheStart()
    {
        InvalidOperationException problem = Assert.Throws<InvalidOperationException>(() =>
            RenamedSettings.Apply(Settings((Old, "0"), (New, "500")), new RenamedSetting(Old, New, "1200", StillWorks: true)));

        Assert.Equal($"{Old} and {New} are the same setting, but their values are different. Remove {Old}.", problem.Message);
    }

    [Fact]
    public void EachProblem_IsInOneMessage_WithoutItsValue()
    {
        // A setting can be a secret, and the message is in the log.
        InvalidOperationException problem = Assert.Throws<InvalidOperationException>(() => RenamedSettings.Apply(
            Settings(("a", "secret-1"), ("b", "secret-2"), ("d", "secret-3")),
            new RenamedSetting("a", "c", ""),
            new RenamedSetting("b", "d", "", StillWorks: true)));

        Assert.Equal(["a", "b"], problem.Message.Split(Environment.NewLine).Select(line => line.Split(' ')[0]));
        Assert.DoesNotContain("secret", problem.Message, StringComparison.Ordinal);
    }

    private static IConfigurationRoot Settings(params (string Key, string? Value)[] settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create(setting.Key, setting.Value))).Build();

    /// <summary>Keeps what a service would write into its log.</summary>
    private sealed class Lines : List<string>, ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Add($"{logLevel} {eventId.Id} {formatter(state, exception)}");
    }
}
