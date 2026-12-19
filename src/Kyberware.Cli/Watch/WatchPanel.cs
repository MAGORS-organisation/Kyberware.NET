using System.Text;

using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Watch;

/// <summary>
/// Lays out the panel of <c>kyberware watch</c> for a terminal size: a box at most <see cref="MaxBoxWidth"/> columns
/// wide that never touches the last column, so no line wraps. Pure: the same view and size give the same lines.
/// </summary>
/// <remarks>
/// <para>
/// From top to bottom: the title line with the time of the last event, the subtitle, a blank line, the four numbers
/// with their sparklines, a blank line, the rows of the background reads, the recent deliveries when there is room,
/// the notice when there is one, and the bottom line with the keys and the server. Every content line is
/// <c>│ </c>, the content padded or clipped to the box, and <c> │</c>; widths are terminal cells, and a clipped text
/// ends in <c>…</c> without splitting a wide character.
/// </para>
/// <para>
/// Without the deliveries and with one line per row the panel needs 12 lines (13 with a notice). A text row that does
/// not fit continues on one more line, broken after the last space that fits, while the height allows; rows wrap from
/// the top, and any other one is clipped. A row of units never wraps: its optional units go first. The deliveries
/// take what is left, at most <see cref="MaxDeliveries"/> lines. Below <see cref="MinWidth"/> columns or
/// <see cref="MinHeight"/> rows two lines ask for a larger window instead.
/// </para>
/// </remarks>
internal static class WatchPanel
{
    /// <summary>The widest box.</summary>
    public const int MaxBoxWidth = 100;

    /// <summary>The fewest columns the panel is drawn in.</summary>
    public const int MinWidth = 61;

    /// <summary>The fewest rows the panel is drawn in.</summary>
    public const int MinHeight = 13;

    /// <summary>The cells of the label column of the numbers and rows.</summary>
    public const int LabelWidth = 13;

    /// <summary>The cells the numbers are right-aligned in.</summary>
    public const int ValueWidth = 9;

    /// <summary>The widest sparkline.</summary>
    public const int MaxSparkline = 60;

    /// <summary>The narrowest sparkline; a narrower one is left out.</summary>
    public const int MinSparkline = 8;

    /// <summary>The most delivery lines.</summary>
    public const int MaxDeliveries = 5;

    /// <summary>The most cells of the event type of a delivery line.</summary>
    private const int MaxEventWidth = 26;

    /// <summary>The most cells of the host of a delivery line.</summary>
    private const int MaxHostWidth = 24;

    /// <summary>The indent of a text row's text: the label column, the mark and a space.</summary>
    private const int TextIndent = LabelWidth + 2;

    /// <summary>The cells between a number and its sparkline.</summary>
    private const int SparklineGap = 3;

    /// <summary>The lines of the frame around the content of the box: the top, the subtitle, two blank lines and the bottom.</summary>
    private const int FrameLines = 5;

    /// <summary>The lines the delivery section needs besides its delivery lines: a blank line and the heading.</summary>
    private const int SectionLines = 2;

    /// <summary>What ends a clipped text.</summary>
    private const string Ellipsis = "…";

    /// <summary>The space between two columns of a delivery line.</summary>
    private const string Gap = "  ";

    /// <summary>Lays out the panel.</summary>
    /// <param name="view">What the panel shows.</param>
    /// <param name="size">The terminal size.</param>
    /// <param name="glyphs">The characters of the sparklines (<see cref="Infrastructure.CliContext.Charts"/>).</param>
    /// <returns>The lines from the top; never more than <paramref name="size"/> allows.</returns>
    public static IReadOnlyList<PanelLine> Render(WatchView view, PanelSize size, ChartGlyphs glyphs)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(glyphs);

        if (size.Width < MinWidth || size.Height < MinHeight)
        {
            int width = Math.Max(size.Width - 1, 0);
            return
            [
                new PanelLine([new PanelSegment(Clip(WatchTexts.SmallWindow, width), PanelTone.Plain)]),
                new PanelLine([new PanelSegment(Clip(WatchTexts.PressQ, width), PanelTone.Plain)]),
            ];
        }

        int box = Math.Min(size.Width - 1, MaxBoxWidth);
        int content = box - 4;
        int notice = view.Notice is null ? 0 : 1;
        int fixedLines = FrameLines + view.Metrics.Count + view.Rows.Count;

        List<PanelLine> lines =
        [
            Top(view.Title, view.Right, box),
            Content([new PanelSegment(view.Subtitle, PanelTone.Dim)], content),
            Content([], content),
        ];

        int sparkline = Math.Min(MaxSparkline, content - LabelWidth - ValueWidth - SparklineGap);
        foreach (MetricView metric in view.Metrics)
        {
            lines.Add(Content(Metric(metric, sparkline, glyphs), content));
        }

        lines.Add(Content([], content));

        int wrapped = 0;
        foreach (RowView row in view.Rows)
        {
            if (!row.IsText)
            {
                lines.Add(Content(Units(row, content), content));
                continue;
            }

            List<List<PanelSegment>> rowLines = TextRow(row, content, mayWrap: fixedLines + notice + wrapped + 1 <= size.Height);
            if (rowLines.Count > 1)
            {
                wrapped++;
            }

            foreach (List<PanelSegment> rowLine in rowLines)
            {
                lines.Add(Content(rowLine, content));
            }
        }

        if (view.Deliveries is { } deliveries)
        {
            int room = size.Height - fixedLines - notice - wrapped - SectionLines;
            int shown = Math.Min(Math.Min(MaxDeliveries, Math.Max(deliveries.Count, 1)), room);
            if (shown >= 1)
            {
                lines.Add(Content([], content));
                lines.Add(Content([new PanelSegment(WatchTexts.RecentDeliveries, PanelTone.Bold)], content));
                if (deliveries.Count == 0)
                {
                    lines.Add(Content([new PanelSegment(Gap + WatchTexts.NoneYet, PanelTone.Dim)], content));
                }
                else
                {
                    foreach (List<PanelSegment> deliveryLine in DeliveryLines([.. deliveries.Take(shown)]))
                    {
                        lines.Add(Content(deliveryLine, content));
                    }
                }
            }
        }

        if (view.Notice is { } shownNotice)
        {
            PanelSegment mark = shownNotice.Warning
                ? new PanelSegment(StatusSymbols.Warning, PanelTone.Attention)
                : new PanelSegment(StatusSymbols.Info, PanelTone.Dim);
            lines.Add(Content([mark, new PanelSegment(" " + TerminalText.Reveal(shownNotice.Text), PanelTone.Plain)], content));
        }

        lines.Add(Bottom(view.Footer, view.Server, box));
        return lines;
    }

    /// <summary>The width of a text in terminal cells.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The cells.</returns>
    internal static int Cells(string text) => text.Length == 0 ? 0 : text.GetCellWidth();

    /// <summary>A text clipped to a number of cells, ending in <c>…</c> when it was clipped; a wide character is never split.</summary>
    /// <param name="text">The text.</param>
    /// <param name="width">The most cells.</param>
    /// <returns>The text, or its clipped form.</returns>
    internal static string Clip(string text, int width)
    {
        if (Cells(text) <= width)
        {
            return text;
        }

        return width <= 0 ? string.Empty : Take(text, width - 1, out _) + Ellipsis;
    }

    /// <summary>The top line: the title, dashes, the time of the last event; the title is clipped when the dashes would vanish.</summary>
    /// <param name="title">The title.</param>
    /// <param name="right">The time of the last event.</param>
    /// <param name="box">The width of the box.</param>
    /// <returns>The line.</returns>
    private static PanelLine Top(string title, string right, int box)
    {
        int fill = box - 8 - Cells(title) - Cells(right);
        if (fill < 1)
        {
            title = Clip(title, box - 9 - Cells(right));
            fill = box - 8 - Cells(title) - Cells(right);
        }

        return new PanelLine(
        [
            new PanelSegment("╭─ ", PanelTone.Dim),
            new PanelSegment(title, PanelTone.Bold),
            new PanelSegment(" " + new string('─', Math.Max(fill, 1)) + " ", PanelTone.Dim),
            new PanelSegment(right, PanelTone.Dim),
            new PanelSegment(" ─╮", PanelTone.Dim),
        ]);
    }

    /// <summary>The bottom line: the footer, dashes and the server; the server is left out when the dashes would vanish.</summary>
    /// <param name="footer">The footer.</param>
    /// <param name="server">The server.</param>
    /// <param name="box">The width of the box.</param>
    /// <returns>The line.</returns>
    private static PanelLine Bottom(string footer, string server, int box)
    {
        int fill = box - 8 - Cells(footer) - Cells(server);
        if (fill >= 1)
        {
            return new PanelLine(
            [
                new PanelSegment("╰─ ", PanelTone.Dim),
                new PanelSegment(footer, PanelTone.Dim),
                new PanelSegment(" " + new string('─', fill) + " ", PanelTone.Dim),
                new PanelSegment(server, PanelTone.Dim),
                new PanelSegment(" ─╯", PanelTone.Dim),
            ]);
        }

        fill = box - 6 - Cells(footer);
        if (fill < 1)
        {
            footer = Clip(footer, box - 7);
            fill = box - 6 - Cells(footer);
        }

        return new PanelLine(
        [
            new PanelSegment("╰─ ", PanelTone.Dim),
            new PanelSegment(footer, PanelTone.Dim),
            new PanelSegment(" " + new string('─', Math.Max(fill, 1)) + "─╯", PanelTone.Dim),
        ]);
    }

    /// <summary>A content line: the border, the segments fitted to the content width, the border.</summary>
    /// <param name="segments">The segments of the content.</param>
    /// <param name="content">The content width.</param>
    /// <returns>The line.</returns>
    private static PanelLine Content(IReadOnlyList<PanelSegment> segments, int content)
    {
        List<PanelSegment> line = [new PanelSegment("│ ", PanelTone.Dim)];
        line.AddRange(Fit(segments, content));
        line.Add(new PanelSegment(" │", PanelTone.Dim));
        return new PanelLine(line);
    }

    /// <summary>
    /// Segments padded with spaces to exactly a width, or clipped to it with <c>…</c> in the tone of the segment where
    /// the clip falls.
    /// </summary>
    /// <param name="segments">The segments.</param>
    /// <param name="width">The width.</param>
    /// <returns>The fitted segments.</returns>
    private static List<PanelSegment> Fit(IReadOnlyList<PanelSegment> segments, int width)
    {
        List<PanelSegment> fitted = [];
        if (width <= 0)
        {
            return fitted;
        }

        int used = 0;
        int total = segments.Sum(segment => Cells(segment.Text));
        if (total <= width)
        {
            fitted.AddRange(segments.Where(segment => segment.Text.Length > 0));
            used = total;
        }
        else
        {
            int limit = width - 1;
            foreach (PanelSegment segment in segments)
            {
                int cells = Cells(segment.Text);
                if (used + cells <= limit)
                {
                    fitted.Add(segment);
                    used += cells;
                    continue;
                }

                string part = Take(segment.Text, limit - used, out int partCells);
                if (part.Length > 0)
                {
                    fitted.Add(segment with { Text = part });
                    used += partCells;
                }

                fitted.Add(new PanelSegment(Ellipsis, segment.Tone));
                used += 1;
                break;
            }
        }

        if (used < width)
        {
            fitted.Add(new PanelSegment(new string(' ', width - used), PanelTone.Plain));
        }

        return fitted;
    }

    /// <summary>A number line: the label, the number right-aligned, and the sparkline when there is room for it.</summary>
    /// <param name="metric">The number.</param>
    /// <param name="sparkline">The width of the sparkline.</param>
    /// <param name="glyphs">The characters of the sparkline.</param>
    /// <returns>The segments.</returns>
    private static List<PanelSegment> Metric(MetricView metric, int sparkline, ChartGlyphs glyphs)
    {
        bool absent = string.Equals(metric.Value, OutputWriter.AbsentValue, StringComparison.Ordinal);
        List<PanelSegment> segments =
        [
            new PanelSegment(PadRight(metric.Label, LabelWidth), PanelTone.Plain),
            new PanelSegment(PadLeft(metric.Value, ValueWidth), metric.Stale || absent ? PanelTone.Dim : PanelTone.Plain),
        ];
        if (sparkline >= MinSparkline)
        {
            segments.Add(new PanelSegment(new string(' ', SparklineGap), PanelTone.Plain));
            segments.Add(new PanelSegment(
                UnicodeChart.Sparkline(metric.Samples, sparkline, glyphs),
                metric.Stale ? PanelTone.Dim : metric.SparklineTone));
        }

        return segments;
    }

    /// <summary>
    /// The lines of a text row: one when the text fits or the row may not wrap (then clipped), else two, the text broken
    /// after the last space that fits (at the cell limit when there is none) and the rest indented and clipped.
    /// </summary>
    /// <param name="row">The row: a mark and a text.</param>
    /// <param name="content">The content width.</param>
    /// <param name="mayWrap">Whether the height allows a second line.</param>
    /// <returns>The segments of each line.</returns>
    private static List<List<PanelSegment>> TextRow(RowView row, int content, bool mayWrap)
    {
        PanelSegment mark = row.Segments.Count > 0 ? row.Segments[0] : new PanelSegment(StatusSymbols.Info, PanelTone.Dim);
        PanelSegment text = row.Segments.Count > 1 ? row.Segments[1] : new PanelSegment(string.Empty, PanelTone.Plain);
        int room = content - TextIndent;

        List<PanelSegment> first = [new PanelSegment(PadRight(row.Label, LabelWidth), PanelTone.Plain), mark, new PanelSegment(" ", PanelTone.Plain)];
        if (Cells(text.Text) <= room)
        {
            first.Add(text);
            return [first];
        }

        if (!mayWrap)
        {
            first.Add(text with { Text = Clip(text.Text, room) });
            return [first];
        }

        (string head, string rest) = Break(text.Text, room);
        first.Add(text with { Text = head });
        List<PanelSegment> second = [new PanelSegment(new string(' ', TextIndent), PanelTone.Plain), text with { Text = Clip(rest, room) }];
        return [first, second];
    }

    /// <summary>
    /// Breaks a text that does not fit: after the last space that fits (or before a space that follows the part that
    /// fits), else at the cell limit.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="room">The cells of the first line.</param>
    /// <returns>The first line and the rest, without the space at the break.</returns>
    private static (string Head, string Tail) Break(string text, int room)
    {
        int used = 0;
        int index = 0;
        int lastSpace = -1;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int cells = Cells(rune.ToString());
            if (used + cells > room)
            {
                break;
            }

            used += cells;
            if (rune.Value == ' ')
            {
                lastSpace = index;
            }

            index += rune.Utf16SequenceLength;
        }

        if (index < text.Length && text[index] == ' ')
        {
            return (text[..index].TrimEnd(), text[(index + 1)..].TrimStart());
        }

        return lastSpace > 0
            ? (text[..lastSpace].TrimEnd(), text[(lastSpace + 1)..].TrimStart())
            : (text[..index], text[index..]);
    }

    /// <summary>
    /// A row of units: the label, then the units with two spaces between them; optional units are left out from the
    /// right until the row fits, and what still does not fit is clipped.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="content">The content width.</param>
    /// <returns>The segments.</returns>
    private static List<PanelSegment> Units(RowView row, int content)
    {
        List<List<PanelSegment>> units = [];
        List<bool> optional = [];
        foreach (PanelSegment segment in row.Segments)
        {
            if (units.Count == 0 || string.Equals(segment.Text, RowView.Separator, StringComparison.Ordinal))
            {
                units.Add([]);
                optional.Add(segment.Optional);
                if (units.Count > 1)
                {
                    continue;
                }
            }

            units[^1].Add(segment);
        }

        int room = content - LabelWidth;
        while (units.Count > 1 && optional[^1] && UnitsWidth(units) > room)
        {
            units.RemoveAt(units.Count - 1);
            optional.RemoveAt(optional.Count - 1);
        }

        List<PanelSegment> segments = [new PanelSegment(PadRight(row.Label, LabelWidth), PanelTone.Plain)];
        for (int i = 0; i < units.Count; i++)
        {
            if (i > 0)
            {
                segments.Add(new PanelSegment(RowView.Separator, PanelTone.Plain));
            }

            segments.AddRange(units[i]);
        }

        return segments;
    }

    /// <summary>The cells of units joined with two spaces.</summary>
    /// <param name="units">The units.</param>
    /// <returns>The cells.</returns>
    private static int UnitsWidth(List<List<PanelSegment>> units) =>
        units.Sum(unit => unit.Sum(segment => Cells(segment.Text))) + (RowView.Separator.Length * (units.Count - 1));

    /// <summary>
    /// The delivery lines: <c>  &lt;time&gt;  &lt;mark&gt; &lt;code&gt;  &lt;event&gt;  [&lt;host&gt;  ]&lt;detail&gt;</c>, each column
    /// padded to the widest shown; the host only when the shown lines name more than one.
    /// </summary>
    /// <param name="deliveries">The lines shown.</param>
    /// <returns>The segments of each line.</returns>
    private static List<List<PanelSegment>> DeliveryLines(List<DeliveryLineView> deliveries)
    {
        bool hosts = deliveries
            .Select(delivery => delivery.Host)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Skip(1)
            .Any();
        int time = deliveries.Max(delivery => Cells(delivery.Time));
        int code = deliveries.Max(delivery => Cells(delivery.Code));
        int eventType = Math.Min(MaxEventWidth, deliveries.Max(delivery => Cells(delivery.Event)));
        int host = hosts ? Math.Min(MaxHostWidth, deliveries.Max(delivery => Cells(delivery.Host ?? string.Empty))) : 0;

        List<List<PanelSegment>> lines = [];
        foreach (DeliveryLineView delivery in deliveries)
        {
            bool noCode = string.Equals(delivery.Code, OutputWriter.AbsentValue, StringComparison.Ordinal);
            List<PanelSegment> line =
            [
                new PanelSegment(Gap, PanelTone.Plain),
                new PanelSegment(PadRight(delivery.Time, time), PanelTone.Dim),
                new PanelSegment(Gap, PanelTone.Plain),
                WatchViewBuilder.MarkSegment(delivery.Mark),
                new PanelSegment(" ", PanelTone.Plain),
                new PanelSegment(PadRight(delivery.Code, code), noCode ? PanelTone.Dim : PanelTone.Plain),
                new PanelSegment(Gap + PadRight(Clip(delivery.Event, MaxEventWidth), eventType), PanelTone.Plain),
            ];
            if (hosts)
            {
                line.Add(new PanelSegment(Gap + PadRight(Clip(delivery.Host ?? string.Empty, MaxHostWidth), host), PanelTone.Plain));
            }

            if (delivery.Detail is { } detail)
            {
                line.Add(new PanelSegment(Gap, PanelTone.Plain));
                line.Add(new PanelSegment(detail, PanelTone.Dim));
            }

            lines.Add(line);
        }

        return lines;
    }

    /// <summary>The longest start of a text that fits a number of cells; a wide character that does not fit is left out.</summary>
    /// <param name="text">The text.</param>
    /// <param name="cells">The most cells.</param>
    /// <param name="used">The cells the start takes.</param>
    /// <returns>The start.</returns>
    private static string Take(string text, int cells, out int used)
    {
        used = 0;
        int index = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int width = Cells(rune.ToString());
            if (used + width > cells)
            {
                break;
            }

            used += width;
            index += rune.Utf16SequenceLength;
        }

        return text[..index];
    }

    /// <summary>A text padded with spaces on the right to a number of cells.</summary>
    /// <param name="text">The text.</param>
    /// <param name="cells">The cells.</param>
    /// <returns>The padded text; the text itself when it is as wide or wider.</returns>
    private static string PadRight(string text, int cells)
    {
        int missing = cells - Cells(text);
        return missing > 0 ? text + new string(' ', missing) : text;
    }

    /// <summary>A text padded with spaces on the left to a number of cells.</summary>
    /// <param name="text">The text.</param>
    /// <param name="cells">The cells.</param>
    /// <returns>The padded text; the text itself when it is as wide or wider.</returns>
    private static string PadLeft(string text, int cells)
    {
        int missing = cells - Cells(text);
        return missing > 0 ? new string(' ', missing) + text : text;
    }
}
