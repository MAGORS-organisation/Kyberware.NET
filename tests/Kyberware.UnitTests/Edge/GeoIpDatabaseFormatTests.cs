using System.Text;

using Kyberware.Domain.Clients;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// Both services decide with this class whether a file is a GeoIP database that the edge node can use: the
/// control plane before it installs a file, and the edge node before it loads one.
/// </summary>
public sealed class GeoIpDatabaseFormatTests
{
    private static readonly byte[] Marker = [0xAB, 0xCD, 0xEF, .. "MaxMind.com"u8];
    private static readonly byte[] Key = [0x4D, .. "database_type"u8];

    [Theory]
    [InlineData("GeoLite2-Country", true)]
    [InlineData("GeoLite2-City", true)]
    [InlineData("DBIP-City-Lite", true)]
    [InlineData("GeoLite2-ASN", false)]
    [InlineData("GeoIP2-Enterprise", false)]
    [InlineData("geolite2-country", false)]
    public void TheEdition_SaysWhetherTheEdgeNodeCanUseADatabase(string type, bool usable)
    {
        byte[] database = TestGeoIpDatabase.Build(
            type, DateTimeOffset.UnixEpoch.AddYears(56), ("203.0.113.0/24", "SK", null));

        Assert.True(GeoIpDatabaseFormat.TryReadEdition(database, out string? edition));

        Assert.Equal(type, edition);
        Assert.Equal(usable, GeoIpDatabaseFormat.HasCountries(edition!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>Rate limited</body></html>")]
    [InlineData("MaxMind.com")]
    public void AFileWithoutMetadata_IsNotADatabase(string content)
    {
        Assert.False(GeoIpDatabaseFormat.TryReadEdition(Encoding.UTF8.GetBytes(content), out string? edition));
        Assert.Null(edition);
    }

    [Fact]
    public void ALongName_IsReadToItsEnd()
    {
        // From 29 bytes, the length has a byte of its own.
        const string Name = "A name with more than 28 bytes, for the City edition";
        byte[] file = [.. Marker, .. Key, 0x40 | 29, (byte)(Name.Length - 29), .. Encoding.ASCII.GetBytes(Name), 0x00];

        Assert.True(GeoIpDatabaseFormat.TryReadEdition(file, out string? edition));
        Assert.Equal(Name, edition);
    }

    [Theory]
    [InlineData("no edition")]
    [InlineData("a pointer")]
    [InlineData("a length above 284 bytes")]
    [InlineData("a name that is cut off")]
    [InlineData("a value that is cut off")]
    public void MetadataInAnotherForm_LeavesTheAnswerToTheReader(string metadata)
    {
        byte[] file =
        [
            .. Marker,
            .. metadata switch
            {
                "no edition" => "Gnothing"u8.ToArray(),
                "a pointer" => [.. Key, 0x20, 0x05],
                "a length above 284 bytes" => [.. Key, 0x40 | 30, 0x00, 0x00],
                "a name that is cut off" => [.. Key, 0x40 | 13, .. "GeoLite2"u8],
                _ => Key,
            },
        ];

        Assert.True(GeoIpDatabaseFormat.TryReadEdition(file, out string? edition));
        Assert.Null(edition);
    }
}
