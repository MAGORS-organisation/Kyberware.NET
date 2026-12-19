namespace Kyberware.Cli.Overview;

/// <summary>
/// The setup section of the <c>kyberware status</c> document: <c>{"done","total","steps"}</c>.
/// </summary>
/// <param name="Done">How many steps are <see cref="StatusState.Ok"/>.</param>
/// <param name="Total">How many steps there are, <see cref="SetupChecklist.Total"/>.</param>
/// <param name="Steps">The steps, in order: domain, DNS check, app, first link, SDK key.</param>
internal sealed record StatusSetup(int Done, int Total, IReadOnlyList<StatusItem> Steps);
