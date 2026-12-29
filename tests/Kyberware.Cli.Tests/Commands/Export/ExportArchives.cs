using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace Kyberware.Cli.Tests.Commands.Export;

/// <summary>
/// Workspace export archives as ZIP bytes, built with <c>System.IO.Compression</c> in the server's layout
/// (eleven <c>.ndjson</c> entries, <c>manifest.json</c> last with the row counts and the omission
/// sentences), and every broken variant the archive check refuses.
/// </summary>
internal static class ExportArchives
{
    public const string ExportPath = "/api/v1/exports/tenant";

    /// <summary>The name the server suggests for the export of <c>acme</c>.</summary>
    public const string SuggestedName = "kyberware-export-acme-20261205171203.zip";

    /// <summary>The name the CLI falls back on at the harness's clock (2026-12-01T12:00:00Z).</summary>
    public const string FallbackName = "kyberware-export-20261201120000.zip";

    public const string TenantId = "0193b114-8e2f-7a10-b3c4-4e7f0a31c9d2";

    /// <summary>The omission sentences of export layout 2.0, as the server writes them.</summary>
    public static readonly string[] ServerOmissions =
    [
        "api_keys.hash: the Argon2id hash of every control plane key is omitted. A key is replaced, never recovered.",
        "sdk_keys: omitted entirely, for the same reason. Re-issue them from the API.",
        "api_keys.revoked_at: the revoked keys are omitted. The API lists them at /api/v1/api-keys?include_revoked=true.",
        "webhook_subscriptions.secret_encrypted: the shared signing secret is omitted. Rotate the subscription to obtain a new one.",
        "webhook_deliveries: the deliveries are omitted. The API lists them at /api/v1/webhooks/deliveries.",
        "links.quarantined_at: the links in quarantine are omitted. The API lists them at /api/v1/links?include_quarantined=true.",
        "link_versions: the older versions of a link are omitted. The API lists them at /api/v1/links/{id}/versions.",
        "domain_verifications: the results of the domain checks are omitted. The API lists them at"
            + " /api/v1/domains/{id}/verifications.",
        "installs.login_key_hash: only a release before 1.0.0-b1 stored this hash of a login key. It is omitted, because nothing"
            + " uses it.",
        "audit_log.actor_id: null for a quarantine, its end, and a decision about an abuse report. It identifies a key or a person"
            + " of the instance operator and is not part of a tenant's own data.",
        "click_events: the raw click stream is not in this archive. It is partitioned, and it is subject to the configured"
            + " retention policy. The analytics export endpoint has only reports of it, in CSV or Parquet.",
        "sdk_events: the raw events of the SDKs are not in this archive, for the same reasons. The reports have the number and the"
            + " value of the conversions.",
        "click_login_hints: the login hints are omitted, because they expire (after 24 hours by default).",
        "claim_codes: the claim codes are omitted, because they expire (after 60 minutes by default).",
        "signing_keys: engine key material, never a tenant's data.",
    ];

    /// <summary>The sentences of a server that does not name each omission.</summary>
    public static readonly string[] FewerOmissions =
    [
        .. ServerOmissions.Where(omission => omission.Split(':')[0] is not ("api_keys.revoked_at" or "webhook_deliveries"
            or "links.quarantined_at" or "link_versions" or "domain_verifications" or "sdk_events")),
    ];

    /// <summary>The entries of the server's layout with the rows of the summary example, in archive order.</summary>
    public static readonly (string Name, int Rows)[] ServerRows =
    [
        ("tenant.ndjson", 1),
        ("domains.ndjson", 2),
        ("apps.ndjson", 2),
        ("campaigns.ndjson", 3),
        ("links.ndjson", 1204),
        ("webhooks.ndjson", 1),
        ("api_keys.ndjson", 4),
        ("installs.ndjson", 1833),
        ("attributions.ndjson", 912),
        ("abuse_reports.ndjson", 0),
        ("audit_log.ndjson", 2511),
    ];

    /// <summary>The server's layout: every entry with its rows, then the manifest that counts them.</summary>
    public static byte[] Server(string schemaVersion = "2.0", IEnumerable<string>? omissions = null)
    {
        List<(string Name, byte[] Data)> entries = [.. ServerRows.Select(entry => (entry.Name, Rows(entry.Rows)))];
        Dictionary<string, long> counts = ServerRows.ToDictionary(entry => entry.Name, entry => (long)entry.Rows, StringComparer.Ordinal);
        entries.Add(("manifest.json", ManifestBytes(counts, schemaVersion, omissions)));
        return Zip(entries);
    }

    /// <summary>A small archive: the entries given, then a manifest that counts them as given.</summary>
    public static byte[] WithEntries(IEnumerable<(string Name, byte[] Data)> entries, IReadOnlyDictionary<string, long> counts) =>
        Zip([.. entries, ("manifest.json", ManifestBytes(counts))]);

    /// <summary>Rows of JSON, each ended with a line feed: <c>{"id":1}</c>, <c>{"id":2}</c> and on.</summary>
    public static byte[] Rows(int count) =>
        Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(1, count).Select(row => string.Create(CultureInfo.InvariantCulture, $"{{\"id\":{row}}}\n"))));

    /// <summary>The manifest as the server writes it (snake_case, the entry names as the keys of <c>counts</c>).</summary>
    public static JsonObject Manifest(IReadOnlyDictionary<string, long> counts, string schemaVersion = "2.0", IEnumerable<string>? omissions = null)
    {
        JsonObject countObject = new();
        foreach (KeyValuePair<string, long> count in counts)
        {
            countObject[count.Key] = count.Value;
        }

        return new JsonObject
        {
            ["schema_version"] = schemaVersion,
            ["tenant_id"] = TenantId,
            ["tenant_slug"] = "acme",
            ["generated_at"] = "2026-12-05T17:12:03+00:00",
            ["producer"] = "Kyberware",
            ["counts"] = countObject,
            ["omissions"] = new JsonArray([.. (omissions ?? ServerOmissions).Select(omission => (JsonNode?)omission)]),
        };
    }

    /// <summary>The bytes of <see cref="Manifest"/>.</summary>
    public static byte[] ManifestBytes(IReadOnlyDictionary<string, long> counts, string schemaVersion = "2.0", IEnumerable<string>? omissions = null) =>
        Encoding.UTF8.GetBytes(Manifest(counts, schemaVersion, omissions).ToJsonString());

    /// <summary>A ZIP archive of the entries, in order, compressed as the server compresses them.</summary>
    public static byte[] Zip(IEnumerable<(string Name, byte[] Data)> entries)
    {
        using MemoryStream bytes = new();
        using (ZipArchive archive = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using Stream stream = entry.Open();
                stream.Write(data);
            }
        }

        return bytes.ToArray();
    }

    /// <summary>A broken archive by the name of its fault, for the tests that run every one through the command.</summary>
    public static byte[] Broken(string fault) => fault switch
    {
        "not a zip" => Encoding.UTF8.GetBytes("<html><body>Maintenance</body></html>"),
        "empty" => [],
        "no manifest" => Zip([("links.ndjson", Rows(2))]),
        "manifest first" => Zip([("manifest.json", ManifestBytes(Counts(("links.ndjson", 2)))), ("links.ndjson", Rows(2))]),
        "manifest unreadable" => Zip([("links.ndjson", Rows(2)), ("manifest.json", Encoding.UTF8.GetBytes("{\"schema_version\":"))]),
        "manifest too large" => Zip([("links.ndjson", Rows(2)), ("manifest.json", LargeManifest())]),
        "count mismatch" => WithEntries([("links.ndjson", Rows(3))], Counts(("links.ndjson", 2))),
        "counted entry missing" => WithEntries([("links.ndjson", Rows(2))], Counts(("links.ndjson", 2), ("audit_log.ndjson", 5))),
        "seven problems" => SevenMismatches(),
        "expands too far" => Expanding(),
        "overlapping entries" => Overlapping(),
        _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "No such broken archive."),
    };

    /// <summary>Counts for a manifest.</summary>
    public static Dictionary<string, long> Counts(params (string Name, long Rows)[] counts) =>
        counts.ToDictionary(count => count.Name, count => count.Rows, StringComparer.Ordinal);

    /// <summary>Seven entries whose rows all differ from the manifest's counts.</summary>
    public static byte[] SevenMismatches()
    {
        (string Name, byte[] Data)[] entries =
        [
            .. Enumerable.Range(1, 7).Select(index => (string.Create(CultureInfo.InvariantCulture, $"t{index}.ndjson"), Rows(index))),
        ];
        Dictionary<string, long> counts = entries.ToDictionary(entry => entry.Name, _ => 100L, StringComparer.Ordinal);
        return WithEntries(entries, counts);
    }

    /// <summary>
    /// An entry of 50 MB of line feeds, which deflate compresses far past 200:1, so the check stops long before
    /// it read it all.
    /// </summary>
    public static byte[] Expanding()
    {
        byte[] lines = new byte[50 * 1024 * 1024];
        Array.Fill(lines, (byte)'\n');
        return WithEntries([("installs.ndjson", lines)], Counts(("installs.ndjson", lines.Length)));
    }

    /// <summary>
    /// Data that expands about 20:1, small enough per entry, which 40 central-directory records share: the sum of
    /// what they expand to passes 200 times the archive's length, as a ZIP of overlapping entries does.
    /// </summary>
    public static byte[] Overlapping(int copies = 40)
    {
        // Every 64th byte is a letter that a hash of its position picks, so deflate finds no long repeats.
        byte[] data = new byte[1024 * 1024];
        for (int i = 0; i < data.Length; i++)
        {
            uint hash = unchecked((uint)i * 2654435761u);
            hash ^= hash >> 15;
            data[i] = i % 64 == 0 ? (byte)('a' + (hash % 26)) : (byte)'\n';
        }

        byte[] zip = Zip([("links.ndjson", data), ("manifest.json", ManifestBytes(Counts()))]);
        int end = zip.Length - 22;
        Assert.Equal(0x06054b50u, BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end)));
        int total = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(end + 10));
        int directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end + 16));

        List<byte[]> records = [];
        int position = directory;
        for (int i = 0; i < total; i++)
        {
            int length = 46
                + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(position + 28))
                + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(position + 30))
                + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(position + 32));
            records.Add(zip[position..(position + length)]);
            position += length;
        }

        using MemoryStream output = new();
        output.Write(zip, 0, directory);
        for (int copy = 0; copy < copies; copy++)
        {
            output.Write(Rename(records[0], string.Create(CultureInfo.InvariantCulture, $"part{copy:00}.ndjson")));
        }

        output.Write(records[1]);
        int size = (int)output.Length - directory;
        byte[] record = zip[end..];
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8), (ushort)(copies + 1));
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(10), (ushort)(copies + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), (uint)directory);
        output.Write(record);
        return output.ToArray();
    }

    /// <summary>A manifest over 1 MiB that is valid JSON all the same.</summary>
    private static byte[] LargeManifest() =>
        ManifestBytes(Counts(("links.ndjson", 2)), omissions: [new string('x', 1024 * 1024 + 16)]);

    /// <summary>A central-directory record with another file name.</summary>
    private static byte[] Rename(byte[] record, string name)
    {
        int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(28));
        byte[] nameBytes = Encoding.ASCII.GetBytes(name);
        byte[] renamed = new byte[record.Length - nameLength + nameBytes.Length];
        record.AsSpan(0, 46).CopyTo(renamed);
        BinaryPrimitives.WriteUInt16LittleEndian(renamed.AsSpan(28), (ushort)nameBytes.Length);
        nameBytes.CopyTo(renamed, 46);
        record.AsSpan(46 + nameLength).CopyTo(renamed.AsSpan(46 + nameBytes.Length));
        return renamed;
    }
}
