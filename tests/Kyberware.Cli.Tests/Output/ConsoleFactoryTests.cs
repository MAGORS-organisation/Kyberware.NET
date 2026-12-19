using System.Globalization;
using Kyberware.Cli.Output;
using Spectre.Console;

namespace Kyberware.Cli.Tests.Output;

public sealed class ConsoleFactoryTests
{
    [Fact]
    public void Console_without_colors_writes_plain_text_only()
    {
        using StringWriter writer = new(CultureInfo.InvariantCulture);
        IAnsiConsole console = ConsoleFactory.Create(writer, colors: false);

        console.MarkupLine("[bold red]Kyberware[/] [dim]ready[/]");

        Assert.Equal("Kyberware ready", writer.ToString().TrimEnd());
        Assert.DoesNotContain(OutputSamples.Esc, writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Console_with_colors_writes_ansi_styles()
    {
        using StringWriter writer = new(CultureInfo.InvariantCulture);
        IAnsiConsole console = ConsoleFactory.Create(writer, colors: true);

        console.MarkupLine("[bold]Kyberware[/]");

        Assert.Contains(OutputSamples.Esc + "[1mKyberware", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Console_over_a_buffer_has_a_fixed_width()
    {
        using StringWriter writer = new(CultureInfo.InvariantCulture);
        IAnsiConsole console = ConsoleFactory.Create(writer, colors: false);

        Assert.Equal(ConsoleFactory.NonTerminalWidth, console.Profile.Width);
    }

    [Fact]
    public void Console_over_a_buffer_never_breaks_a_long_line()
    {
        using StringWriter writer = new(CultureInfo.InvariantCulture);
        IAnsiConsole console = ConsoleFactory.Create(writer, colors: false);
        string line = string.Join(' ', Enumerable.Repeat("https://links.autumn-campaign.shop.example.com/spring-sale", 40));

        console.WriteLine(line);

        Assert.True(line.Length > 2000, "The line is not long enough to prove anything.");
        string[] expected = [line];
        Assert.Equal(expected, OutputCapture.RawLines(writer.ToString()));
    }
}
