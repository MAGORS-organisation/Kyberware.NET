using System.Text.Json;

using Kyberware.Domain.Serialization;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// A time of a request names one instant. Without <c>Z</c> and without an offset it is UTC, and not a time in the time zone
/// of the server, in which .NET reads the body of a request.
/// </summary>
public sealed class Rfc3339Tests
{
    [Theory]
    [InlineData("2026-12-24T18:00:00Z", "2026-12-24T18:00:00.0000000+00:00")]
    [InlineData("2026-12-24T18:00:00+01:00", "2026-12-24T17:00:00.0000000+00:00")]
    [InlineData("2026-12-24T18:00:00-05:30", "2026-12-24T23:30:00.0000000+00:00")]
    [InlineData("2026-12-24T18:00:00.5Z", "2026-12-24T18:00:00.5000000+00:00")]
    [InlineData("2026-12-24T18:00:00.1234567+01:00", "2026-12-24T17:00:00.1234567+00:00")]
    [InlineData("2026-12-24T18:00:00.12345678Z", "2026-12-24T18:00:00.1234567+00:00")]
    [InlineData("2026-12-24T18:00:00.123456789Z", "2026-12-24T18:00:00.1234567+00:00")] // Go and Java write nine digits.
    [InlineData("2026-12-24T18:00:00.999999999-05:30", "2026-12-24T23:30:00.9999999+00:00")]
    [InlineData("2026-12-24T18:00:00.12345678901234567890Z", "2026-12-24T18:00:00.1234567+00:00")]
    [InlineData("2026-12-24T18:00Z", "2026-12-24T18:00:00.0000000+00:00")] // Java writes no seconds when they are zero.
    [InlineData("2026-12-24T18:00+01:00", "2026-12-24T17:00:00.0000000+00:00")]
    public void ATimeWithAnOffset_IsRead(string text, string expected)
    {
        Assert.True(Rfc3339.TryParse(text, out DateTimeOffset time));
        Assert.Equal(expected, time.ToString("O"));
        Assert.Equal(time, JsonSerializer.Deserialize<DateTimeOffset>("\"" + text + "\"", ControlCore.Json));
    }

    [Theory]
    [InlineData("2026-12-24T18:00:00", "2026-12-24T18:00:00.0000000+00:00")]
    [InlineData("2026-07-24T18:00:00", "2026-07-24T18:00:00.0000000+00:00")] // Many time zones have another offset in the summer.
    [InlineData("2026-12-24T18:00:00.123456", "2026-12-24T18:00:00.1234560+00:00")] // Python writes this for a time without a zone.
    [InlineData("2026-12-24T18:00:00.123456789", "2026-12-24T18:00:00.1234567+00:00")]
    [InlineData("2026-12-24T18:00", "2026-12-24T18:00:00.0000000+00:00")]
    public void ATimeWithoutAnOffset_IsUtc(string text, string expected)
    {
        Assert.True(Rfc3339.TryParse(text, out DateTimeOffset time));
        Assert.Equal(expected, time.ToString("O"));
        Assert.Equal(expected, JsonSerializer.Deserialize<DateTimeOffset>("\"" + text + "\"", ControlCore.Json).ToString("O"));
    }

    [Theory]
    [InlineData("2026-12-24")]
    [InlineData("2026-12-24Z")]
    [InlineData("2026-12-24 18:00:00Z")]
    [InlineData("2026-12-24T18:00:00 01:00")] // A plus sign that is not encoded in a query string.
    [InlineData("2026-12-24T18:00:00+0100")]
    [InlineData("2026-12-24T18:00-0530")]
    [InlineData("2026-12-24T18:00:00+01")]
    [InlineData("2026-12-24T18:00:00.12345678+01")]
    [InlineData("2026-12-24T18:00:00,123456789Z")]
    [InlineData("2026-12-24T25:00:00Z")]
    [InlineData("12/24/2026")]
    [InlineData("12/24/2026 18:00:00 +01:00")]
    [InlineData("Thu, 24 Dec 2026 18:00:00 GMT")]
    [InlineData("1766599200")]
    [InlineData(" 2026-12-24T18:00:00Z")]
    [InlineData("")]
    public void EachOtherText_IsRefused(string text)
    {
        Assert.False(Rfc3339.TryParse(text, out _));

        JsonException refusal = Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<DateTimeOffset?>("\"" + text + "\"", ControlCore.Json));
        Assert.Equal(Rfc3339.Expected, refusal.Message);
    }

    [Fact]
    public void AnAnswer_HasTheSameFormAsBefore()
    {
        DateTimeOffset time = new(2026, 12, 24, 18, 0, 0, 120, TimeSpan.Zero);

        Assert.Equal(JsonSerializer.Serialize(time), JsonSerializer.Serialize(time, ControlCore.Json));
        Assert.Equal("null", JsonSerializer.Serialize<DateTimeOffset?>(null, ControlCore.Json));
    }
}
