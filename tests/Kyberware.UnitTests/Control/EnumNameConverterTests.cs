using System.Text.Json;

using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// An enumeration value of a request is exactly one of its names. An answer can also have a number, because
/// <c>1.0.0-a3</c> could store one that has no name.
/// </summary>
public sealed class EnumNameConverterTests
{
    [Fact]
    public void EachName_IsReadAndWritten()
    {
        foreach (RoutingActionKind action in Enum.GetValues<RoutingActionKind>())
        {
            string json = JsonSerializer.Serialize(action, KyberwareJson.Default);

            Assert.Equal(json, JsonSerializer.Serialize(action, ControlCore.Json));
            Assert.Equal(action, JsonSerializer.Deserialize<RoutingActionKind>(json, ControlCore.Json));
        }
    }

    [Theory]
    [InlineData("1")]
    [InlineData("\"1\"")]
    [InlineData("\"Web\"")] // 1.0.0-a3 read a name in each of these spellings.
    [InlineData("\"WEB\"")]
    [InlineData("\"AppOrStore\"")]
    [InlineData("\"app_or_store, store_only\"")] // The converter of .NET reads this as app_only.
    [InlineData("\" web\"")]
    [InlineData("\"\"")]
    [InlineData("\"\\ud800\"")]
    [InlineData("null")]
    public void EachOtherValue_IsRefused(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RoutingActionKind>(json, ControlCore.Json));

    [Fact]
    public void ANumberWithoutAName_IsWritten() =>
        Assert.Equal("9", JsonSerializer.Serialize((InterstitialMode)9, ControlCore.Json));
}
