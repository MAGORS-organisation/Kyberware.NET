using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Builds a <see cref="RulesYamlNode"/> tree from the events of YamlDotNet's low-level parser and
/// reports the YAML the CLI does not accept (§3.2 step 2).
/// </summary>
/// <remarks>
/// <para>
/// Only <see cref="Parser"/> is used, never the reflection-based deserializer. Comments are
/// skipped. Anchors and aliases are refused (they would let a small file expand into a large one),
/// as are tags other than the YAML core tags, a second document, a key that appears twice in one
/// mapping, a key that is a list or a mapping, and nesting deeper than <see cref="MaxDepth"/>.
/// </para>
/// <para>
/// Every problem found here is a <see cref="RuleProblemSource.Syntax"/> problem at the path
/// <c>rules</c> with the line and column of the offending text.
/// </para>
/// </remarks>
internal static class RulesYamlTree
{
    /// <summary>The deepest nesting of lists and mappings accepted.</summary>
    public const int MaxDepth = 32;

    /// <summary>The message for an anchor or alias.</summary>
    public const string AnchorsMessage = "Anchors and aliases (& and *) are not supported.";

    /// <summary>The message for a second document in one file.</summary>
    public const string SecondDocumentMessage = "The file holds more than one YAML document.";

    /// <summary>The message for a key that is a list or a mapping.</summary>
    public const string ComplexKeyMessage = "Keys must be plain names.";

    /// <summary>The message for nesting deeper than <see cref="MaxDepth"/>.</summary>
    public const string TooDeepMessage = "The document is nested too deeply.";

    /// <summary>The message for a failure of the parser that is not a YAML error.</summary>
    public const string NotYamlMessage = "The file is not valid YAML.";

    /// <summary>The prefix of the YAML core tags, written <c>!!</c> in a document.</summary>
    private const string CoreTagPrefix = "tag:yaml.org,2002:";

    /// <summary>Parses a document into a tree.</summary>
    /// <param name="text">The YAML text, without a byte order mark.</param>
    /// <param name="problems">Receives the syntax problems.</param>
    /// <returns>
    /// The root node; <see langword="null"/> when the text holds no document or when parsing stopped
    /// at a problem (then <paramref name="problems"/> is not empty).
    /// </returns>
    public static RulesYamlNode? Build(string text, List<RuleProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(problems);

        List<ParsingEvent>? events = ReadEvents(text, problems);
        if (events is null)
        {
            return null;
        }

        // StreamStart, then either StreamEnd or DocumentStart, the root node, DocumentEnd, StreamEnd.
        int position = 1;
        if (position >= events.Count || events[position] is not DocumentStart)
        {
            return null;
        }

        position++;
        return ReadNode(events, ref position, 1, problems);
    }

    /// <summary>
    /// Reads every event of the first document; a second document stops the reading, and so does the
    /// first list or mapping nested deeper than <see cref="MaxDepth"/>.
    /// </summary>
    /// <param name="text">The YAML text.</param>
    /// <param name="problems">Receives a problem when the text is not valid YAML.</param>
    /// <returns>
    /// The events without comments, or <see langword="null"/> after a problem. After a list or mapping
    /// that is nested too deeply the events end with its start, which the tree then refuses.
    /// </returns>
    /// <remarks>
    /// The depth is counted while the events stream in, so the parser never scans the rest of a deeply
    /// nested document: YamlDotNet looks at every open flow level for every token, so a megabyte of
    /// <c>[</c> would otherwise take minutes before the tree could refuse it.
    /// </remarks>
    private static List<ParsingEvent>? ReadEvents(string text, List<RuleProblem> problems)
    {
        List<ParsingEvent> events = [];
        using StringReader reader = new(text);
        Parser parser = new(reader);
        int documents = 0;
        int open = 0;
        try
        {
            while (parser.MoveNext())
            {
                ParsingEvent? current = parser.Current;
                if (current is null or Comment)
                {
                    continue;
                }

                if (current is DocumentStart && ++documents > 1)
                {
                    problems.Add(Problem(SecondDocumentMessage, current.Start));
                    return null;
                }

                events.Add(current);
                if (current is SequenceStart or MappingStart && ++open > MaxDepth)
                {
                    // The tree reaches this start at the same depth and refuses it there, after the
                    // problems of everything before it, as it would with the whole document read.
                    break;
                }

                if (current is SequenceEnd or MappingEnd)
                {
                    open--;
                }
            }
        }
        catch (YamlException exception)
        {
            problems.Add(Problem(exception.Message, exception.Start));
            return null;
        }
        catch (Exception exception)
            when (exception is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            // The scanner lets a few malformed escapes, such as a reversed surrogate pair, escape as
            // framework exceptions; their messages mean nothing to the user.
            problems.Add(new RuleProblem(RulesSchema.RulesKey, NotYamlMessage, null, null, RuleProblemSource.Syntax));
            return null;
        }

        return events;
    }

    /// <summary>Reads the node that starts at <paramref name="position"/> and moves past its last event.</summary>
    /// <param name="events">The events.</param>
    /// <param name="position">The index of the node's first event; on return, the index after its last.</param>
    /// <param name="depth">The nesting level of the node, 1 for the root.</param>
    /// <param name="problems">Receives the problems.</param>
    /// <returns>The node, or <see langword="null"/> when reading had to stop.</returns>
    private static RulesYamlNode? ReadNode(List<ParsingEvent> events, ref int position, int depth, List<RuleProblem> problems)
    {
        if (position >= events.Count)
        {
            problems.Add(new RuleProblem(RulesSchema.RulesKey, NotYamlMessage, null, null, RuleProblemSource.Syntax));
            return null;
        }

        ParsingEvent current = events[position];
        switch (current)
        {
            case AnchorAlias alias:
                problems.Add(Problem(AnchorsMessage, alias.Start));
                position++;
                return RulesYamlNode.ForScalar(string.Empty, true, null, Line(alias.Start), Column(alias.Start));

            case Scalar scalar:
                string? scalarTag = CheckNode(scalar, problems);
                position++;
                return RulesYamlNode.ForScalar(
                    scalar.Value, scalar.Style == ScalarStyle.Plain, scalarTag, Line(scalar.Start), Column(scalar.Start));

            case SequenceStart sequence:
                return ReadSequence(sequence, events, ref position, depth, problems);

            case MappingStart mapping:
                return ReadMapping(mapping, events, ref position, depth, problems);

            default:
                problems.Add(Problem(NotYamlMessage, current.Start));
                return null;
        }
    }

    /// <summary>Reads a sequence and its items.</summary>
    /// <param name="start">The event that starts the sequence.</param>
    /// <param name="events">The events.</param>
    /// <param name="position">The index of <paramref name="start"/>; on return, the index after the sequence.</param>
    /// <param name="depth">The nesting level of the sequence.</param>
    /// <param name="problems">Receives the problems.</param>
    /// <returns>The node, or <see langword="null"/> when reading had to stop.</returns>
    private static RulesYamlNode? ReadSequence(
        SequenceStart start, List<ParsingEvent> events, ref int position, int depth, List<RuleProblem> problems)
    {
        if (depth > MaxDepth)
        {
            problems.Add(Problem(TooDeepMessage, start.Start));
            return null;
        }

        string? tag = CheckNode(start, problems);
        position++;
        List<RulesYamlNode> items = [];
        while (position < events.Count && events[position] is not SequenceEnd)
        {
            RulesYamlNode? item = ReadNode(events, ref position, depth + 1, problems);
            if (item is null)
            {
                return null;
            }

            items.Add(item);
        }

        position++;
        return RulesYamlNode.ForSequence(items, tag, Line(start.Start), Column(start.Start));
    }

    /// <summary>Reads a mapping and its entries, refusing complex and repeated keys.</summary>
    /// <param name="start">The event that starts the mapping.</param>
    /// <param name="events">The events.</param>
    /// <param name="position">The index of <paramref name="start"/>; on return, the index after the mapping.</param>
    /// <param name="depth">The nesting level of the mapping.</param>
    /// <param name="problems">Receives the problems.</param>
    /// <returns>The node, or <see langword="null"/> when reading had to stop.</returns>
    private static RulesYamlNode? ReadMapping(
        MappingStart start, List<ParsingEvent> events, ref int position, int depth, List<RuleProblem> problems)
    {
        if (depth > MaxDepth)
        {
            problems.Add(Problem(TooDeepMessage, start.Start));
            return null;
        }

        string? tag = CheckNode(start, problems);
        position++;
        List<(RulesYamlNode Key, RulesYamlNode Value)> entries = [];
        HashSet<string> keys = new(StringComparer.Ordinal);
        while (position < events.Count && events[position] is not MappingEnd)
        {
            RulesYamlNode? key = ReadNode(events, ref position, depth + 1, problems);
            if (key is null)
            {
                return null;
            }

            RulesYamlNode? value = ReadNode(events, ref position, depth + 1, problems);
            if (value is null)
            {
                return null;
            }

            if (key.Kind != RulesYamlNodeKind.Scalar)
            {
                problems.Add(Problem(ComplexKeyMessage, key.Line, key.Column));
            }
            else if (!keys.Add(key.Value ?? string.Empty))
            {
                problems.Add(Problem("The key \"" + key.Value + "\" appears twice.", key.Line, key.Column));
            }

            entries.Add((key, value));
        }

        position++;
        return RulesYamlNode.ForMapping(entries, tag, Line(start.Start), Column(start.Start));
    }

    /// <summary>Refuses an anchor and a tag outside the YAML core tags on a node.</summary>
    /// <param name="node">The event that starts the node.</param>
    /// <param name="problems">Receives the problems.</param>
    /// <returns>The core tag without its prefix, or <see langword="null"/> when the node has none.</returns>
    private static string? CheckNode(NodeEvent node, List<RuleProblem> problems)
    {
        if (!node.Anchor.IsEmpty)
        {
            problems.Add(Problem(AnchorsMessage, node.Start));
        }

        if (node.Tag.IsEmpty)
        {
            return null;
        }

        string tag = node.Tag.Value;
        if (tag.StartsWith(CoreTagPrefix, StringComparison.Ordinal))
        {
            string name = tag[CoreTagPrefix.Length..];
            if (name is "str" or "int" or "bool" or "null" or "seq" or "map")
            {
                return name;
            }

            tag = "!!" + name;
        }

        problems.Add(Problem("Tags such as " + tag + " are not supported.", node.Start));
        return null;
    }

    /// <summary>Creates a syntax problem at a parser position.</summary>
    /// <param name="message">The message.</param>
    /// <param name="mark">The position.</param>
    /// <returns>The problem.</returns>
    private static RuleProblem Problem(string message, Mark mark) => Problem(message, Line(mark), Column(mark));

    /// <summary>Creates a syntax problem at a line and column.</summary>
    /// <param name="message">The message.</param>
    /// <param name="line">The 1-based line, or 0 when unknown.</param>
    /// <param name="column">The 1-based column, or 0 when unknown.</param>
    /// <returns>The problem.</returns>
    private static RuleProblem Problem(string message, int line, int column) =>
        new(
            RulesSchema.RulesKey,
            message,
            line > 0 ? line : (int?)null,
            line > 0 && column > 0 ? column : (int?)null,
            RuleProblemSource.Syntax);

    /// <summary>The line of a parser position.</summary>
    /// <param name="mark">The position.</param>
    /// <returns>The 1-based line, or 0 when unknown.</returns>
    private static int Line(Mark mark) => (int)Math.Clamp(mark.Line, 0, int.MaxValue);

    /// <summary>The column of a parser position.</summary>
    /// <param name="mark">The position.</param>
    /// <returns>The 1-based column, or 0 when unknown.</returns>
    private static int Column(Mark mark) => (int)Math.Clamp(mark.Column, 0, int.MaxValue);
}
