namespace Kyberware.Analytics.Postgres;

/// <summary>Row shape of the breakdown query, mapped by Dapper: one row for each amount of a key.</summary>
internal sealed class BreakdownRawRow
{
    /// <summary>Value of the grouped dimension.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Clicks in the group.</summary>
    public long Clicks { get; set; }

    /// <summary>Installs in the group.</summary>
    public long Installs { get; set; }

    /// <summary>Currency of <see cref="Value"/>; <see langword="null"/> when the events named no valid one.</summary>
    public string? Currency { get; set; }

    /// <summary>Summed conversion values of the group in this currency; <see langword="null"/> when the group has none.</summary>
    public decimal? Value { get; set; }
}
