using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;

namespace Kyberware.Cli.Commands.Status;

/// <summary>
/// The CSV of <c>kyberware status</c>: one row per item, the setup steps first, with the columns
/// <c>section,id,state,summary,next,then,or,dns_name,dns_value</c> (<c>then</c> joined with <c>;</c>,
/// absent values empty).
/// </summary>
internal static class StatusColumns
{
    /// <summary>The <c>section</c> of a setup step.</summary>
    public const string SetupSection = "setup";

    /// <summary>The <c>section</c> of a health check.</summary>
    public const string HealthSection = "health";

    /// <summary>The rows of a report: every setup step, then every health check, each with its section.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The rows, in order.</returns>
    public static IReadOnlyList<(string Section, StatusItem Item)> Rows(StatusReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return
        [
            .. report.Setup.Steps.Select(item => (Section: SetupSection, Item: item)),
            .. report.Health.Select(item => (Section: HealthSection, Item: item)),
        ];
    }

    /// <summary>The CSV columns.</summary>
    /// <returns>
    /// <c>section</c>, <c>id</c>, <c>state</c> (as in the documents, for example <c>not_visible</c>),
    /// <c>summary</c>, <c>next</c>, <c>then</c>, <c>or</c>, <c>dns_name</c> and <c>dns_value</c>.
    /// </returns>
    public static IReadOnlyList<Column<(string Section, StatusItem Item)>> Csv() =>
    [
        new("section", row => row.Section),
        new("id", row => row.Item.Id),
        new("state", row => StatusItemView.StateName(row.Item.State)),
        new("summary", row => row.Item.Summary),
        new("next", row => row.Item.Next),
        new("then", row => row.Item.Then is { Count: > 0 } then ? string.Join(';', then) : null),
        new("or", row => row.Item.Or),
        new("dns_name", row => row.Item.DnsRecord?.Name),
        new("dns_value", row => row.Item.DnsRecord?.Value),
    ];
}
