using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Abuse;

/// <summary>The links <see cref="ReportLinks.ReadAsync"/> looked up for the table of <c>kyberware abuse reports</c>.</summary>
/// <param name="Links">The links that were read, by link id.</param>
/// <param name="Capped">Whether the reports named more than <see cref="ReportLinks.MaxLookups"/> links, so the others were not looked up.</param>
/// <param name="Failed">Whether a lookup failed, so its rows show the link id.</param>
internal sealed record ReportLinkRead(IReadOnlyDictionary<string, LinkResponse> Links, bool Capped, bool Failed);
