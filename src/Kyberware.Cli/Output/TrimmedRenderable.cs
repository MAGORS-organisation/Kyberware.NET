using Spectre.Console.Rendering;

namespace Kyberware.Cli.Output;

/// <summary>
/// Renders another renderable without the spaces at the end of its lines.
/// </summary>
/// <remarks>
/// <para>
/// Spectre pads every cell of a table to the width of its column, the last column included, so each
/// shorter row of a table or a label/value block would end in spaces up to the longest value. On a writer
/// that is not a terminal the longest value sets that width alone: a target URL of 2,000 characters
/// would put about 2,000 spaces after every other row of a file or a pipe, which a pager shows as blank
/// screen rows.
/// </para>
/// <para>
/// The padding comes in segments of its own that hold nothing but spaces, and Spectre ends every line
/// of a table with <see cref="Segment.LineBreak"/>. Leaving out the whitespace segments right before a
/// line break, or at the end, therefore removes the padding without touching a value or its style.
/// Nothing visible is lost: the styles of the CLI change only the color, weight and intensity of text,
/// none of which shows on a space.
/// </para>
/// </remarks>
internal sealed class TrimmedRenderable : Renderable
{
    /// <summary>The renderable whose lines are trimmed.</summary>
    private readonly IRenderable _inner;

    /// <summary>Creates the wrapper.</summary>
    /// <param name="inner">The renderable whose lines are trimmed, usually a table or a grid.</param>
    public TrimmedRenderable(IRenderable inner)
    {
        ArgumentNullException.ThrowIfNull(inner);

        _inner = inner;
    }

    /// <inheritdoc/>
    protected override Measurement Measure(RenderOptions options, int maxWidth) => _inner.Measure(options, maxWidth);

    /// <inheritdoc/>
    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        List<Segment> result = [];
        List<Segment> spaces = [];
        foreach (Segment segment in _inner.Render(options, maxWidth))
        {
            // A line break is whitespace too, so it is recognized first.
            if (segment.IsLineBreak)
            {
                spaces.Clear();
                result.Add(segment);
            }
            else if (segment.IsWhiteSpace)
            {
                spaces.Add(segment);
            }
            else
            {
                result.AddRange(spaces);
                spaces.Clear();
                result.Add(segment);
            }
        }

        return result;
    }
}
