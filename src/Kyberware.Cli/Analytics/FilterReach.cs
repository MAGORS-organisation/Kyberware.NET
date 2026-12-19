namespace Kyberware.Cli.Analytics;

/// <summary>
/// How far the analytics filters reach for the numbers a heading describes
/// (<see cref="AnalyticsFilter.Describe(FilterReach, string?)"/>): <c>country</c> and <c>platform</c>
/// always narrow clicks, but beyond clicks their reach differs by report.
/// </summary>
internal enum FilterReach
{
    /// <summary>
    /// The four totals (clicks, installs, attributed installs, conversions) of a summary, a funnel, a
    /// time series export or the <c>watch</c> panel: <c>country</c> narrows the clicks only, and
    /// <c>platform</c> narrows the clicks and installs but not the conversions.
    /// </summary>
    Totals,

    /// <summary>Numbers counted through their click, as in a breakdown: every filter narrows them all.</summary>
    Clicks,

    /// <summary>Installs counted by the install itself, as in the attribution quality: only <c>platform</c> narrows them.</summary>
    Installs,
}
