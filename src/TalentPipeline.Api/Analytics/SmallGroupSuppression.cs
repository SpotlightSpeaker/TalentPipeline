namespace TalentPipeline.Analytics;

/// <summary>
/// The fewer-than-five rule shared by every chart, table, drilldown, and export. Zero is shown because it identifies
/// nobody.
/// </summary>
internal static class SmallGroupSuppression
{
    internal const int Threshold = 5;

    /// <summary>
    /// A mentor scorecard metric needs at least three responses or events. The mentor sees only their own aggregates,
    /// and below the minimum neither the value nor the number of observations is shown.
    /// </summary>
    internal const int ScorecardMinimum = 3;

    /// <summary>True when a measure is based on enough observations to be shown.</summary>
    internal static bool HasEnough(int observations, int minimum = Threshold) => observations >= minimum;

    internal static readonly ReportCount Withheld = new(null, true);

    internal static bool IsSmall(int value) => value is > 0 and < Threshold;

    /// <summary>Withholds a count that is small, or whose filter leaves out a small group.</summary>
    internal static ReportCount Protect(CellMeasure cell) =>
        IsSmall(cell.Filtered) || IsSmall(cell.Excluded) ? Withheld : new ReportCount(cell.Filtered, false);

    /// <summary>
    /// Protects cells that add up to a total shown elsewhere. When only one cell is withheld, its value would be the
    /// total minus the others, so the smallest other cell is withheld too.
    /// </summary>
    internal static ReportCount[] ProtectSeries(CellMeasure[] cells)
    {
        var protectedCells = cells.Select(Protect).ToArray();
        if (protectedCells.Count(cell => cell.Suppressed) != 1)
            return protectedCells;

        var partner = Enumerable.Range(0, cells.Length).Where(index => !protectedCells[index].Suppressed)
            .OrderBy(index => cells[index].Filtered == 0 ? 1 : 0).ThenBy(index => cells[index].Filtered)
            .ThenBy(index => index).Cast<int?>().FirstOrDefault();
        if (partner is { } index)
            protectedCells[index] = Withheld;
        return protectedCells;
    }
}

/// <summary>A filtered count and the number of participants the filter left out of the same cell.</summary>
internal readonly record struct CellMeasure(int Filtered, int Excluded);
