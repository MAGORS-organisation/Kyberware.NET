using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// Writes a small, valid database in the MaxMind format, so that a test needs neither the network nor a
/// licensed file in the repository.
/// </summary>
/// <remarks>
/// The format is a binary tree over the bits of the address (24-bit records, IPv4 below <c>::/96</c>), 16
/// zero bytes, the data records, a marker and the metadata. Every value here is shorter than 29 bytes, so
/// its length fits into the control byte.
/// </remarks>
internal static class TestGeoIpDatabase
{
    private static readonly byte[] Marker = [0xAB, 0xCD, 0xEF, .. "MaxMind.com"u8];

    /// <summary>Builds a database.</summary>
    /// <param name="type">Edition, for example <c>GeoLite2-Country</c>.</param>
    /// <param name="built">Build time for the metadata.</param>
    /// <param name="entries">Networks that do not overlap, with their country and, for a City edition, their region.</param>
    /// <returns>The content of the <c>.mmdb</c> file.</returns>
    internal static byte[] Build(
        string type,
        DateTimeOffset built,
        params (string Network, string Country, string? Region)[] entries)
    {
        // A record is 0 when nothing is there, n + 1 for node n and -(offset + 1) for a data record.
        List<int[]> nodes = [[0, 0]];
        using MemoryStream data = new();

        foreach ((string network, string country, string? region) in entries)
        {
            IPNetwork parsed = IPNetwork.Parse(network);
            byte[] prefix = parsed.BaseAddress.GetAddressBytes();
            byte[] address = [.. new byte[16 - prefix.Length], .. prefix];
            int length = parsed.PrefixLength + ((16 - prefix.Length) * 8);
            int leaf = -((int)data.Length + 1);
            int node = 0;

            for (int bit = 0; bit < length; bit++)
            {
                int side = (address[bit / 8] >> (7 - (bit % 8))) & 1;

                if (bit == length - 1)
                {
                    nodes[node][side] = leaf;
                    break;
                }

                if (nodes[node][side] == 0)
                {
                    nodes.Add([0, 0]);
                    nodes[node][side] = nodes.Count;
                }

                node = nodes[node][side] - 1;
            }

            Map(data, region is null ? 1 : 2);
            Text(data, "country");
            Map(data, 1);
            Text(data, "iso_code");
            Text(data, country);

            if (region is not null)
            {
                Text(data, "subdivisions");
                List(data, 1);
                Map(data, 1);
                Text(data, "iso_code");
                Text(data, region);
            }
        }

        using MemoryStream file = new();
        byte[] record = new byte[4];

        foreach (int value in nodes.SelectMany(static node => node))
        {
            BinaryPrimitives.WriteInt32BigEndian(record, value switch
            {
                0 => nodes.Count,
                > 0 => value - 1,
                _ => nodes.Count + 16 - value - 1,
            });
            file.Write(record, 1, 3);
        }

        file.Write(new byte[16]);
        data.WriteTo(file);
        file.Write(Marker);

        Map(file, 9);
        Text(file, "node_count");
        Number(file, 6, (ulong)nodes.Count);
        Text(file, "record_size");
        Number(file, 5, 24);
        Text(file, "ip_version");
        Number(file, 5, 6);
        Text(file, "database_type");
        Text(file, type);
        Text(file, "languages");
        List(file, 1);
        Text(file, "en");
        Text(file, "binary_format_major_version");
        Number(file, 5, 2);
        Text(file, "binary_format_minor_version");
        Number(file, 5, 0);
        Text(file, "build_epoch");
        Number(file, 9, (ulong)built.ToUnixTimeSeconds());
        Text(file, "description");
        Map(file, 1);
        Text(file, "en");
        Text(file, "Kyberware test data");

        return file.ToArray();
    }

    private static void Map(Stream stream, int count) => Control(stream, 7, count);

    private static void List(Stream stream, int count) => Control(stream, 11, count);

    private static void Text(Stream stream, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Control(stream, 2, bytes.Length);
        stream.Write(bytes);
    }

    private static void Number(Stream stream, int type, ulong value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        byte[] significant = [.. bytes.SkipWhile(static b => b == 0)];
        Control(stream, type, significant.Length);
        stream.Write(significant);
    }

    private static void Control(Stream stream, int type, int size)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, 28);

        if (type <= 7)
        {
            stream.WriteByte((byte)((type << 5) | size));
        }
        else
        {
            stream.WriteByte((byte)size);
            stream.WriteByte((byte)(type - 7));
        }
    }
}
