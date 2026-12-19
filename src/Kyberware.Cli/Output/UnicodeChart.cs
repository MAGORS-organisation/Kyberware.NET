namespace Kyberware.Cli.Output;

/// <summary>
/// Charts drawn with block characters, one cell per character: a sparkline of eight heights and a
/// horizontal bar with eighths of a cell, or with <see cref="ChartGlyphs.Basic"/> three heights and
/// halves of a cell. The callers draw them only in the table format on a terminal; JSON, YAML and
/// CSV carry the numbers.
/// </summary>
internal static class UnicodeChart
{
    /// <summary>The eight heights of a sparkline, lowest first (<see cref="ChartGlyphs.Full"/>).</summary>
    public const string Ticks = "▁▂▃▄▅▆▇█";

    /// <summary>
    /// A sparkline of the last <paramref name="width"/> values, one character each: the smallest of them
    /// is the lowest height (<c>▁</c>), the largest the full cell (<c>█</c>), the others in between in a
    /// straight line. When they are all equal every character is the lowest height for zero and
    /// <see cref="ChartGlyphs.Steady"/> (<c>▄</c>) otherwise.
    /// </summary>
    /// <param name="values">The values, oldest first.</param>
    /// <param name="width">The most characters to draw.</param>
    /// <param name="glyphs">The characters; <see cref="ChartGlyphs.Full"/> when <see langword="null"/>.</param>
    /// <returns>The sparkline; empty for no values or a width of 0.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is negative.</exception>
    public static string Sparkline(IReadOnlyList<long> values, int width, ChartGlyphs? glyphs = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ChartGlyphs chars = glyphs ?? ChartGlyphs.Full;
        string ticks = chars.Ticks;

        int count = Math.Min(values.Count, width);
        if (count == 0)
        {
            return string.Empty;
        }

        int start = values.Count - count;
        long min = long.MaxValue;
        long max = long.MinValue;
        for (int i = start; i < values.Count; i++)
        {
            min = Math.Min(min, values[i]);
            max = Math.Max(max, values[i]);
        }

        char[] line = new char[count];
        if (min == max)
        {
            Array.Fill(line, min == 0 ? ticks[0] : chars.Steady);
            return new string(line);
        }

        decimal range = (decimal)max - min;
        for (int i = 0; i < count; i++)
        {
            decimal position = ((decimal)values[start + i] - min) * (ticks.Length - 1) / range;
            int tick = (int)decimal.Round(position, MidpointRounding.AwayFromZero);
            line[i] = ticks[Math.Clamp(tick, 0, ticks.Length - 1)];
        }

        return new string(line);
    }

    /// <summary>
    /// A horizontal bar: <paramref name="share"/> of <paramref name="width"/> cells, as full blocks and
    /// at most one partial block, rounded to the nearest eighth of a cell (to the nearest half with
    /// <see cref="ChartGlyphs.Basic"/>).
    /// </summary>
    /// <param name="share">The share, from 0 to 1; values outside are clamped.</param>
    /// <param name="width">The cells of a full bar.</param>
    /// <param name="glyphs">The characters; <see cref="ChartGlyphs.Full"/> when <see langword="null"/>.</param>
    /// <returns>For example <c>██████▌</c>; empty for a share of 0 or a width of 0.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is negative.</exception>
    public static string Bar(decimal share, int width, ChartGlyphs? glyphs = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ChartGlyphs chars = glyphs ?? ChartGlyphs.Full;
        int parts = chars.CellParts;

        decimal clamped = Math.Clamp(share, 0m, 1m);
        int units = (int)decimal.Round(clamped * width * parts, MidpointRounding.AwayFromZero);
        if (units == 0)
        {
            return string.Empty;
        }

        string full = new(chars.Ticks[^1], units / parts);
        int rest = units % parts;
        return rest == 0 ? full : full + chars.Partials[rest - 1];
    }
}
