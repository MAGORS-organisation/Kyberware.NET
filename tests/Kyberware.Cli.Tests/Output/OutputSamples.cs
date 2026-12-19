using System.Globalization;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Output;

/// <summary>Shared data for the output tests.</summary>
internal static class OutputSamples
{
    /// <summary>The escape character that starts every ANSI sequence.</summary>
    public static string Esc { get; } = new((char)0x1B, 1);

    /// <summary>The columns of a link list: name, a right-aligned click count, the target.</summary>
    public static Column<SampleLink>[] LinkColumns { get; } =
    [
        new("Name", link => link.Name),
        new("Clicks", link => link.Clicks.ToString(CultureInfo.InvariantCulture), AlignRight: true),
        new("Target", link => link.TargetUrl),
    ];

    /// <summary>Two links; the second has no target.</summary>
    public static SampleLink[] Links() =>
    [
        new("alpha", 12, "https://a.example/?a=1&b=2", true),
        new("b", 12345, null, false),
    ];

    /// <summary>A workspace as the API returns it.</summary>
    public static TenantResponse Tenant() => new()
    {
        Id = Guid.Parse("0193a7c2-0000-7000-8000-000000000001", CultureInfo.InvariantCulture),
        Slug = "acme",
        Name = "Acme",
        Status = "active",
        ConsentMode = "opt_in",
        CreatedAt = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero),
    };

    /// <summary>Joins lines with <c>\n</c> and ends the text with one.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The text.</returns>
    public static string Text(params string[] lines) => string.Join('\n', lines) + "\n";
}
