using System.Globalization;
using System.Text;

namespace Kyberware.Cli.Tests.Watch;

/// <summary>
/// A small terminal for the panel tests: it plays the text the panel wrote to standard output and keeps the final
/// screen. It understands what the panel writes: cursor positions (CUP), erase in line from the cursor (EL 0), erase in
/// display from the cursor and of the whole screen (ED 0 and 2); colors and styles (SGR) are counted and otherwise
/// ignored; cursor visibility (<c>?25l</c>, <c>?25h</c>) and the alternate screen (<c>?1049h</c>, <c>?1049l</c>) are
/// recorded. The alternate screen is not emulated: the lines stay as the last frame left them.
/// </summary>
internal sealed class ScreenBuffer
{
    /// <summary>The escape character.</summary>
    private const char Escape = '\u001b';

    /// <summary>The rows of the screen, from the top.</summary>
    private readonly List<StringBuilder> _rows = [];

    /// <summary>The private modes in the order they were set or reset, for example <c>?1049h</c>.</summary>
    private readonly List<string> _modes = [];

    /// <summary>The cursor row, from 0.</summary>
    private int _row;

    /// <summary>The cursor column, from 0.</summary>
    private int _column;

    /// <summary>The final screen: every row with its trailing spaces removed, without the empty rows at the bottom.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            List<string> lines = [.. _rows.Select(row => row.ToString().TrimEnd(' '))];
            while (lines.Count > 0 && lines[^1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            return lines;
        }
    }

    /// <summary>The frames drawn: each starts with the cursor in the first row and column.</summary>
    public int Frames { get; private set; }

    /// <summary>How often the whole screen was erased (ED 2): the entry and every whole frame.</summary>
    public int FullErases { get; private set; }

    /// <summary>How many color or style sequences (SGR) were written.</summary>
    public int StyleSequences { get; private set; }

    /// <summary>How many cursor positions were written.</summary>
    public int CursorPositions { get; private set; }

    /// <summary>The private modes in the order they were set or reset, for example <c>?1049h</c> and <c>?25l</c>.</summary>
    public IReadOnlyList<string> Modes => _modes;

    /// <summary>Whether a line feed was written.</summary>
    public bool LineFeeds { get; private set; }

    /// <summary>Plays a text.</summary>
    /// <param name="output">The text written to standard output.</param>
    /// <returns>The screen.</returns>
    public static ScreenBuffer Play(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        ScreenBuffer screen = new();
        screen.Feed(output);
        return screen;
    }

    /// <summary>Plays more text.</summary>
    /// <param name="text">The text.</param>
    /// <exception cref="InvalidOperationException">The text holds a sequence the panel never writes.</exception>
    public void Feed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        int index = 0;
        while (index < text.Length)
        {
            char c = text[index];
            if (c == Escape)
            {
                index = Sequence(text, index);
                continue;
            }

            switch (c)
            {
                case '\n':
                    LineFeeds = true;
                    _row++;
                    _column = 0;
                    break;
                case '\r':
                    _column = 0;
                    break;
                default:
                    Put(c);
                    break;
            }

            index++;
        }
    }

    /// <summary>Plays one escape sequence.</summary>
    /// <param name="text">The text.</param>
    /// <param name="start">The index of the escape character.</param>
    /// <returns>The index after the sequence.</returns>
    private int Sequence(string text, int start)
    {
        if (start + 1 >= text.Length || text[start + 1] != '[')
        {
            throw new InvalidOperationException("The panel wrote an escape sequence that is not a CSI sequence.");
        }

        int end = start + 2;
        while (end < text.Length && !char.IsAsciiLetter(text[end]))
        {
            end++;
        }

        if (end >= text.Length)
        {
            throw new InvalidOperationException("The panel wrote an unfinished escape sequence.");
        }

        string parameters = text[(start + 2)..end];
        char final = text[end];
        if (parameters.StartsWith('?'))
        {
            _modes.Add(parameters + final);
            return end + 1;
        }

        switch (final)
        {
            case 'H':
                string[] parts = parameters.Split(';');
                _row = Number(parts[0]) - 1;
                _column = (parts.Length > 1 ? Number(parts[1]) : 1) - 1;
                CursorPositions++;
                if (_row == 0 && _column == 0)
                {
                    Frames++;
                }

                break;
            case 'K':
                EraseLine();
                break;
            case 'J':
                EraseDisplay(parameters);
                break;
            case 'm':
                StyleSequences++;
                break;
            default:
                throw new InvalidOperationException("The panel wrote a sequence the test terminal does not know: " + final + ".");
        }

        return end + 1;
    }

    /// <summary>Erases from the cursor to the end of its row.</summary>
    private void EraseLine()
    {
        if (_row < _rows.Count && _column < _rows[_row].Length)
        {
            _rows[_row].Length = _column;
        }
    }

    /// <summary>Erases from the cursor to the end of the screen (0) or the whole screen (2).</summary>
    /// <param name="parameters">The parameter of the sequence.</param>
    private void EraseDisplay(string parameters)
    {
        if (parameters == "2")
        {
            FullErases++;
            _rows.Clear();
            return;
        }

        EraseLine();
        if (_row + 1 < _rows.Count)
        {
            _rows.RemoveRange(_row + 1, _rows.Count - _row - 1);
        }
    }

    /// <summary>Writes a character at the cursor and moves it on.</summary>
    /// <param name="c">The character.</param>
    private void Put(char c)
    {
        while (_rows.Count <= _row)
        {
            _rows.Add(new StringBuilder());
        }

        StringBuilder row = _rows[_row];
        if (row.Length < _column)
        {
            row.Append(' ', _column - row.Length);
        }

        if (_column < row.Length)
        {
            row[_column] = c;
        }
        else
        {
            row.Append(c);
        }

        _column++;
    }

    /// <summary>A parameter of a sequence: 1 when it is empty.</summary>
    /// <param name="text">The parameter.</param>
    /// <returns>The number.</returns>
    private static int Number(string text) =>
        text.Length == 0 ? 1 : int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
}
