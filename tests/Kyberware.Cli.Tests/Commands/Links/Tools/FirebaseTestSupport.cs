using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary>Builds CSV files as the Firebase Dynamic Links export describes them.</summary>
internal static class FirebaseTestSupport
{
    /// <summary>The short link of a row that names none of its own.</summary>
    public const string ShortLink = "https://example.page.link/abcd";

    /// <summary>The deep link of a row that names none of its own.</summary>
    public const string DeepLink = "https://shop.example.com/product/42";

    /// <summary>The field names of the export guide, in its order; the brackets hold the parameter of a Dynamic Link.</summary>
    public static IReadOnlyList<string> DocumentedNames { get; } =
    [
        "Short link", "Deep link (link)", "Android package name (apn)", "Android fallback link (afl)",
        "Android minimum package version code (amv)", "iOS bundle ID (ibi)", "iOS fallback link (ifl)", "iOS custom scheme (ius)",
        "iOS iPad fallback link (ipfl)", "iOS iPad bundle ID (ipbi)", "iOS app store ID (isi)", "iOS minimum version (imv)",
        "Enable forced redirect? (efr)", "Desktop fallback link (ofl)", "Social title (st)", "Social description (sd)",
        "Social image link (si)", "UTM source (utm_source)", "UTM medium (utm_medium)", "UTM campaign (utm_campaign)",
        "UTM term (utm_term)", "UTM content (utm_content)", "iTunes connect at", "iTunes connect ct", "iTunes connect mt",
        "iTunes connect pt", "Archived?", "Link name", "Creation timestamp",
    ];

    /// <summary>The cells of one record: a short link, a deep link and the other cells that are not empty.</summary>
    public static Dictionary<FirebaseField, string> Row(params (FirebaseField Field, string Value)[] cells)
    {
        Dictionary<FirebaseField, string> row = new()
        {
            [FirebaseField.ShortLink] = ShortLink,
            [FirebaseField.DeepLink] = DeepLink,
        };
        foreach ((FirebaseField field, string value) in cells)
        {
            row[field] = value;
        }

        return row;
    }

    /// <summary>A file with every documented column and one record per row.</summary>
    public static string Export(params Dictionary<FirebaseField, string>[] rows)
    {
        FirebaseField[] fields = Enum.GetValues<FirebaseField>();
        IEnumerable<string> records = rows.Select(row => Record(fields.Select(field => row.GetValueOrDefault(field, string.Empty))));
        return string.Concat(records.Prepend(Record(DocumentedNames)).Select(record => record + "\r\n"));
    }

    /// <summary>The one row of a file with one record, as the reader understands it.</summary>
    public static FirebaseRow Read(params (FirebaseField Field, string Value)[] cells) =>
        Assert.Single(FirebaseExportReader.Read(Export(Row(cells))).Rows);

    /// <summary>One CSV record with every value in quotes.</summary>
    public static string Record(IEnumerable<string> values) =>
        string.Join(',', values.Select(value => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""));
}
