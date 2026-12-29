using System.Text;

using Kyberware.Control.Features.Links;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>The limit of a bulk import. <c>RealServerHttpTests</c> sends an import above it.</summary>
public sealed class LimitedBodyTests
{
    [Theory]
    [InlineData("", "", false)]
    [InlineData("12345", "12345", false)]
    [InlineData("123456", "123456", false)]
    [InlineData("1234567", "123456", true)]
    [InlineData("1234567890123", "123456", true)]
    [InlineData("žžžž", "žžž", true)] // Two bytes for each character.
    public async Task TheStreamEnds_AtTheEndOfTheBody_OrAtTheLimit(string body, string expected, bool isTooLarge)
    {
        // The limit is at the end of a read, in the middle of one, or in a read of its own.
        foreach (int size in (int[])[1, 2, 4, 6, 100])
        {
            using MemoryStream all = new(Encoding.UTF8.GetBytes(body));
            await using LimitedBody limited = new(all, most: 6);
            List<byte> found = [];
            byte[] buffer = new byte[size];

            while (await limited.ReadAsync(buffer, TestContext.Current.CancellationToken) is > 0 and int read)
            {
                found.AddRange(buffer[..read]);
            }

            Assert.Equal((size, expected, isTooLarge), (size, Encoding.UTF8.GetString([.. found]), limited.IsTooLarge));

            // A StreamReader asks again after the end.
            Assert.Equal(0, await limited.ReadAsync(buffer, TestContext.Current.CancellationToken));
            Assert.Equal(isTooLarge, limited.IsTooLarge);
        }
    }
}
