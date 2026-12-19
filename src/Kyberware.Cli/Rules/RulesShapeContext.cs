namespace Kyberware.Cli.Rules;

/// <summary>
/// What <see cref="RulesShapeReader"/> collects while it walks a document: the shape problems and
/// the position of every path it read.
/// </summary>
internal sealed class RulesShapeContext
{
    /// <summary>Creates the context over the caller's collections.</summary>
    /// <param name="problems">Receives the problems.</param>
    /// <param name="positions">Receives the positions by path.</param>
    public RulesShapeContext(List<RuleProblem> problems, Dictionary<string, (int Line, int Column)> positions)
    {
        Problems = problems;
        Positions = positions;
    }

    /// <summary>The problems found so far.</summary>
    public List<RuleProblem> Problems { get; }

    /// <summary>The positions recorded so far.</summary>
    public Dictionary<string, (int Line, int Column)> Positions { get; }

    /// <summary>Records where a path is; the first record of a path wins.</summary>
    /// <param name="path">The validator-style path.</param>
    /// <param name="node">The key or item node at that path.</param>
    public void Record(string path, RulesYamlNode node)
    {
        if (node.Line > 0)
        {
            Positions.TryAdd(path, (node.Line, node.Column));
        }
    }

    /// <summary>Adds a shape problem at a node.</summary>
    /// <param name="path">The validator-style path of the problem.</param>
    /// <param name="message">The message.</param>
    /// <param name="node">The node the problem points at.</param>
    public void Problem(string path, string message, RulesYamlNode node) =>
        Problems.Add(new RuleProblem(
            path,
            message,
            node.Line > 0 ? node.Line : (int?)null,
            node.Line > 0 && node.Column > 0 ? node.Column : (int?)null,
            RuleProblemSource.Shape));
}
