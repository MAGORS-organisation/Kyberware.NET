using System.Globalization;

using Kyberware.Cli.Output;

namespace Kyberware.Cli.Analytics;

/// <summary>
/// The analytics filters after the lookups, as the API takes them: the link id, the campaign (template)
/// id, the country, the platform and whether bots count. The labels name the link and the template in
/// headings and are never sent.
/// </summary>
/// <remarks>
/// The API has no domain filter and no channel filter (channel is a breakdown dimension). <c>country</c>
/// and <c>platform</c> always narrow clicks; how far they reach beyond clicks depends on the report
/// (<see cref="FilterReach"/>).
/// </remarks>
/// <param name="LinkId">The link of <c>--link</c>, a decimal id, or <see langword="null"/>.</param>
/// <param name="CampaignId">The template of <c>--template</c>, or <see langword="null"/>.</param>
/// <param name="Country">The ISO 3166 alpha-2 code in upper case, or <see langword="null"/>.</param>
/// <param name="Platform">The platform in lower case, or <see langword="null"/>.</param>
/// <param name="IncludeBots">Whether crawler and bot clicks count.</param>
/// <param name="LinkLabel">The short link of the link, for example <c>go.example.com/autumn</c>, or <see langword="null"/>; never sent.</param>
/// <param name="TemplateLabel">The name of the template, or <see langword="null"/>; never sent.</param>
internal sealed record AnalyticsFilter(
    string? LinkId,
    Guid? CampaignId,
    string? Country,
    string? Platform,
    bool IncludeBots,
    string? LinkLabel = null,
    string? TemplateLabel = null)
{
    /// <summary>What separates the parts of <see cref="Describe"/>.</summary>
    private const string Separator = " · ";

    /// <summary>The note of a platform filter on the four totals when the caller names none.</summary>
    private const string NotConversions = "(not conversions)";

    /// <summary>No filter: every link, every country and platform, bots left out.</summary>
    public static AnalyticsFilter None { get; } = new(null, null, null, null, IncludeBots: false);

    /// <summary>
    /// The query parameters of the period and the filters, in this order: <c>from</c>, <c>to</c>,
    /// <c>link_id</c>, <c>campaign_id</c>, <c>country</c>, <c>platform</c>, <c>include_bots</c>. Absent
    /// values are left out, and <c>include_bots</c> is sent only as <c>true</c>. The caller adds its own
    /// parameters, such as <c>grain</c>, <c>limit</c>, <c>dimension</c>, <c>report</c>, <c>format</c> or
    /// <c>interval_seconds</c>.
    /// </summary>
    /// <param name="window">
    /// The period, sent as <c>from</c> and <c>to</c> (<see cref="TimeWindow.Wire"/>); <see langword="null"/>
    /// for neither, as for the event stream, which takes <c>from</c> only.
    /// </param>
    /// <param name="clicks">
    /// Whether the report counts clicks. The attribution quality counts installs, which have no country, and bots only
    /// click. Thus the server refuses <c>country</c> and <c>include_bots</c> there, and
    /// <see langword="false"/> leaves them out.
    /// </param>
    /// <returns>A new dictionary the caller may add to.</returns>
    public Dictionary<string, string?> ToQuery(TimeWindow? window, bool clicks = true)
    {
        Dictionary<string, string?> query = new(StringComparer.Ordinal);
        if (window is not null)
        {
            query["from"] = TimeWindow.Wire(window.From);
            query["to"] = TimeWindow.Wire(window.To);
        }

        if (LinkId is not null)
        {
            query["link_id"] = LinkId;
        }

        if (CampaignId is Guid campaign)
        {
            query["campaign_id"] = campaign.ToString("D", CultureInfo.InvariantCulture);
        }

        if (Country is not null && clicks)
        {
            query["country"] = Country;
        }

        if (Platform is not null)
        {
            query["platform"] = Platform;
        }

        if (IncludeBots && clicks)
        {
            query["include_bots"] = "true";
        }

        return query;
    }

    /// <summary>
    /// The filters in words for a heading, joined with <c> · </c> in this order: <c>link &lt;label or
    /// id&gt;</c>, <c>template &lt;label or id&gt;</c>, the country, the platform and the bots, as far as
    /// they reach for the numbers shown. Every value is passed through <see cref="TerminalText.Reveal"/>.
    /// </summary>
    /// <remarks>
    /// <list type="table">
    /// <listheader><term>Part</term><description><see cref="FilterReach.Totals"/>, <see cref="FilterReach.Clicks"/>, <see cref="FilterReach.Installs"/></description></listheader>
    /// <item><term>country</term><description><c>country SK (clicks only)</c>, <c>country SK</c>, left out</description></item>
    /// <item><term>platform</term><description><c>platform ios </c> and the note, <c>platform ios</c>, <c>platform ios</c></description></item>
    /// <item><term>bots</term><description><c>bots excluded</c> or <c>bots included</c> for the first two, left out for installs</description></item>
    /// </list>
    /// </remarks>
    /// <param name="reach">How far the filters reach for the numbers shown.</param>
    /// <param name="platformNote">
    /// The note after a platform filter on the four totals, which depends on how the caller counted;
    /// <see langword="null"/> for <c>(not conversions)</c>.
    /// </param>
    /// <returns>The text; empty when nothing is to be said.</returns>
    public string Describe(FilterReach reach, string? platformNote = null)
    {
        List<string> parts = [];
        if (LinkId is not null)
        {
            parts.Add("link " + TerminalText.Reveal(LinkLabel ?? LinkId));
        }

        if (CampaignId is Guid campaign)
        {
            parts.Add("template " + TerminalText.Reveal(TemplateLabel ?? campaign.ToString("D", CultureInfo.InvariantCulture)));
        }

        if (Country is not null && reach != FilterReach.Installs)
        {
            string country = "country " + TerminalText.Reveal(Country);
            parts.Add(reach == FilterReach.Totals ? country + " (clicks only)" : country);
        }

        if (Platform is not null)
        {
            string platform = "platform " + TerminalText.Reveal(Platform);
            parts.Add(reach == FilterReach.Totals ? platform + " " + (platformNote ?? NotConversions) : platform);
        }

        if (reach != FilterReach.Installs)
        {
            parts.Add(IncludeBots ? "bots included" : "bots excluded");
        }

        return string.Join(Separator, parts);
    }
}
