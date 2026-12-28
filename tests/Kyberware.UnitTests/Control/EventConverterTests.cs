using System.Text;
using System.Text.Json;

using Kyberware.Control.Features.Attribution;
using Kyberware.Domain.Contracts;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// <c>JSON.stringify</c> sends half of an emoji as an escape. One such event must not cost the others of its batch.
/// </summary>
public sealed class EventConverterTests
{
    private const string Good = """{"type": "conversion", "name": "a\ud83d\ude00\\ud83d", "value": 9.5, "properties": {"\ud83d\ude00": "\u017e"}}""";

    [Theory]
    [InlineData("""{"type": "custom", "name": "a\ud83d"}""")]
    [InlineData("""{"type": "custom", "name": "\ude00b"}""")]
    [InlineData("""{"type": "custom", "name": "\ude00\ud83d"}""")]
    [InlineData("""{"type": "custom", "name": "c", "properties": {"k": "\ud83dx"}}""")]
    [InlineData("""{"type": "custom", "name": "c", "properties": {"\ud83d": "v", "k": "v"}}""")]
    [InlineData("""{"type": "link_open", "url": "https://go.example.com/open?title=\ud83d"}""")]
    [InlineData("""{"type": "session", "not_a_member": [{"\ud83d": 1}]}""")]
    [InlineData("null")]
    public async Task AnEventThatCannotBeRead_HasNoType_AndTheOthersAreRead(string wrong)
    {
        IReadOnlyList<EventDto> events = await ReadAsync($"{wrong}, {Good}, {wrong}");

        Assert.Equal([string.Empty, "conversion", string.Empty], events.Select(static candidate => candidate.Type));
        Assert.Equal(("a\U0001F600\\ud83d", 9.5m), (events[1].Name, events[1].Value));
        Assert.Equal(new Dictionary<string, string> { ["\U0001F600"] = "\u017E" }, events[1].Properties);
    }

    /// <summary>The answer to each other error does not change.</summary>
    [Theory]
    [InlineData("""{"type": "custom", "name": 5}""")]
    [InlineData("""{"name": "no type"}""")]
    [InlineData("""{"type": "custom", "name": "a\u"}""")]
    [InlineData("[]")]
    public async Task AnEventThatIsWrongInAnotherWay_IsStillAnError(string wrong) =>
        await Assert.ThrowsAsync<JsonException>(() => ReadAsync($"{Good}, {wrong}"));

    /// <summary>The serializer itself reads such a time in the time zone of the server.</summary>
    [Theory]
    [InlineData("2026-09-03T10:00:00", "2026-09-03T10:00:00.0000000+00:00")]
    [InlineData("2026-01-03T10:00", "2026-01-03T10:00:00.0000000+00:00")]
    [InlineData("2026-09-03", "2026-09-03T00:00:00.0000000+00:00")]
    [InlineData("2026-09-03T10:00:00.5Z", "2026-09-03T10:00:00.5000000+00:00")]
    [InlineData("2026-09-03T10:00:00-05:30", "2026-09-03T10:00:00.0000000-05:30")]
    public async Task ATimeWithoutAnOffset_IsUtc_InAnEventAndInAConsent(string text, string expected)
    {
        EventDto read = Assert.Single(await ReadAsync($$"""{"type": "session", "ts": "{{text}}"}"""));
        ConsentDto consent = JsonSerializer.Deserialize(
            $$$"""{"install_id": "i-1", "platform": "ios", "consent": {"ts": "{{{text}}}"}}""",
            AttributionJsonContext.Default.ResolveRequestDto)!.Consent!;

        Assert.Equal(expected, read.Ts!.Value.ToString("O"));
        Assert.Equal(expected, consent.Ts!.Value.ToString("O"));
    }

    [Theory]
    [InlineData("\"3 September 2026\"")]
    [InlineData("\"\"")]
    [InlineData("1788429600")]
    public async Task ATextThatIsNotATime_IsStillAnError(string value)
    {
        JsonException error = await Assert.ThrowsAsync<JsonException>(() => ReadAsync($$"""{"type": "session", "ts": {{value}}}"""));

        Assert.EndsWith(".ts", error.Path, StringComparison.Ordinal);
    }

    /// <summary>Reads a batch as the route does, but from a stream that gives one byte at a time.</summary>
    private static async Task<IReadOnlyList<EventDto>> ReadAsync(string events)
    {
        await using OneByteAtATime body = new(Encoding.UTF8.GetBytes(
            $$"""{"install_id": "i-1", "platform": "ios", "events": [{{events}}]}"""));

        return (await JsonSerializer.DeserializeAsync(body, EventConverter.Batch, TestContext.Current.CancellationToken))!.Events;
    }

    private sealed class OneByteAtATime(byte[] content) : MemoryStream(content)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..1], cancellationToken);
    }
}
