using System.Globalization;
using Eunomia.Engine.Results;

namespace Eunomia.UI.Controls.Grid;

/// <summary>
/// Status bar aggregates of the selected cells (roadmap Q.5): how many values, and for numbers the sum, average,
/// minimum and maximum; for dates the minimum and maximum. No UI dependency.
/// </summary>
/// <param name="Count">Values that are not NULL (numbers, dates and text).</param>
/// <param name="NumericCount">Of those, the numbers (they make the sum and the average).</param>
/// <param name="IsExact">Sum, average, minimum and maximum in <see cref="decimal"/>; otherwise only the <c>double</c> ones are valid.</param>
/// <param name="IsPartial">The selection had more cells than the limit: only the first ones count.</param>
public sealed record SelectionAggregates(
    long Count,
    long NumericCount,
    bool IsExact,
    decimal Sum,
    decimal Min,
    decimal Max,
    double SumApprox,
    double MinApprox,
    double MaxApprox,
    DateTime? MinDate,
    DateTime? MaxDate,
    bool DatesOnly,
    bool IsPartial,
    long CellsRead)
{
    /// <summary>Exact average (28 significant digits), or <c>null</c> without numbers or when <see cref="IsExact"/> is off.</summary>
    public decimal? Average => IsExact && NumericCount > 0 ? Sum / NumericCount : null;

    public double AverageApprox => NumericCount > 0 ? SumApprox / NumericCount : double.NaN;

    /// <summary>Status bar text: <c>Count: 5   Sum: 15   Avg: 3   Min: 1   Max: 5</c>.</summary>
    public string Format(CultureInfo? culture = null)
    {
        var c = culture ?? CultureInfo.CurrentCulture;
        var parts = new List<string>(6);
        var count = Count.ToString("#,0", c) + (IsPartial ? "+" : string.Empty);
        parts.Add("Count: " + count);
        if (NumericCount > 0)
        {
            if (IsExact)
            {
                parts.Add("Sum: " + Number(Sum, c));
                parts.Add("Avg: " + Number(Math.Round(Average!.Value, 10, MidpointRounding.AwayFromZero), c));
                parts.Add("Min: " + Number(Min, c));
                parts.Add("Max: " + Number(Max, c));
            }
            else
            {
                parts.Add("Sum: " + SumApprox.ToString("G15", c));
                parts.Add("Avg: " + AverageApprox.ToString("G15", c));
                parts.Add("Min: " + MinApprox.ToString("G15", c));
                parts.Add("Max: " + MaxApprox.ToString("G15", c));
            }
        }
        if (MinDate is { } min && MaxDate is { } max)
        {
            parts.Add("Min: " + Date(min));
            parts.Add("Max: " + Date(max));
        }
        var text = string.Join("   ", parts);
        return IsPartial ? text + "   (first " + CellsRead.ToString("#,0", c) + " cells)" : text;
    }

    private static string Number(decimal value, CultureInfo culture) => value.ToString("#,0.############################", culture);

    private string Date(DateTime value) =>
        value.ToString(DatesOnly ? "yyyy-MM-dd" : value.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
}

/// <summary>
/// Accumulates the aggregates of a cell selection (roadmap Q.5). NULL is ignored; text (and binary) only adds to the
/// count. Integers and DECIMAL add up in <see cref="decimal"/>, without the rounding of <c>double</c>; a sum beyond
/// <see cref="decimal"/>'s range (or a FLOAT/DOUBLE value outside it) falls back to <c>double</c>. Pure and single-threaded:
/// <see cref="ComputeAsync"/> runs it off the UI thread.
/// </summary>
public sealed class SelectionAggregator
{
    /// <summary>Cells read at most per selection (beyond that the result says it is partial).</summary>
    public const long DefaultLimit = 5_000_000;

    private long _count;
    private long _numeric;
    private bool _exact = true;
    private decimal _sum;
    private decimal _min;
    private decimal _max;
    private double _sumD;
    private double _minD = double.PositiveInfinity;
    private double _maxD = double.NegativeInfinity;
    private DateTime? _minDate;
    private DateTime? _maxDate;
    private bool _datesOnly = true;
    private long _cells;

    public long Count => _count;

    /// <summary>Cell of a result block (its column type decides how it counts).</summary>
    public void Add(RowBlock block, int row, int column)
    {
        ArgumentNullException.ThrowIfNull(block);
        _cells++;
        if (block.IsNull(row, column))
        {
            return;
        }
        _count++;
        var info = block.Schema[column];
        switch (info.Storage)
        {
            case StorageKind.Int64 when DisplayFormatter.IsBit(info):
                break;
            case StorageKind.Int64:
                AddNumber(block.GetInt64(row, column));
                break;
            case StorageKind.Decimal:
                AddNumber(Scaled(block.GetDecimalUnscaled(row, column), info.Scale));
                break;
            case StorageKind.Double when info.NativeType.StartsWith("FLOAT", StringComparison.OrdinalIgnoreCase):
                // FLOAT is read as double: go back to float first, as the grid does, so 0.1 stays 0.1.
                var single = (float)block.GetDouble(row, column);
                AddDouble(double.Parse(single.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
                break;
            case StorageKind.Double:
                AddDouble(block.GetDouble(row, column));
                break;
            case StorageKind.DateTime:
                AddDate(block.GetDateTime(row, column), IsDateOnly(info));
                break;
            case StorageKind.String when info.IsNumeric:
                // DECIMAL wider than 18 digits and BIGINT UNSIGNED beyond long come as text.
                AddNumericText(block.GetString(row, column));
                break;
        }
    }

    /// <summary>Cell edited in the grid (raw text, <c>null</c> for NULL), read with the type of its column.</summary>
    public void Add(string? text, ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(column);
        _cells++;
        if (text is null)
        {
            return;
        }
        _count++;
        if (column.Storage == StorageKind.Int64 && DisplayFormatter.IsBit(column))
        {
            return;
        }
        if (column.IsNumeric)
        {
            AddNumericText(text);
        }
        else if (column.Storage == StorageKind.DateTime
            && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date))
        {
            AddDate(date, IsDateOnly(column));
        }
    }

    /// <summary>A cell that counts as empty (a new row without a value): read, but not counted.</summary>
    public void AddEmpty() => _cells++;

    public SelectionAggregates Result(bool partial = false) =>
        new(_count, _numeric, _exact, _sum, _numeric > 0 ? _min : 0, _numeric > 0 ? _max : 0, _sumD,
            _numeric > 0 ? _minD : 0, _numeric > 0 ? _maxD : 0, _minDate, _maxDate, _datesOnly, partial, _cells);

    /// <summary>
    /// Aggregates of <paramref name="column"/> on the rows in <paramref name="ranges"/> (inclusive, as in
    /// <see cref="GridSelection.Ranges"/>). Rows in <paramref name="overrides"/> (edited cells, new rows) use that
    /// text instead of the source; rows past the source without an override count as empty. Reads at most
    /// <paramref name="limit"/> cells. Thread-safe as long as the source is; checks the token once per block.
    /// </summary>
    public static async Task<SelectionAggregates> ComputeAsync(
        IRowSource source,
        IReadOnlyList<(long Start, long End)> ranges,
        int column,
        IReadOnlyDictionary<long, string?>? overrides = null,
        long limit = DefaultLimit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(ranges);
        var info = source.Schema[column];
        var sourceRows = source.RowCount.Count;
        var aggregator = new SelectionAggregator();
        foreach (var (start, end) in ranges)
        {
            var row = Math.Max(0, start);
            while (row <= end)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (aggregator._cells >= limit)
                {
                    return aggregator.Result(partial: true);
                }
                if (row >= sourceRows)
                {
                    // New rows: only their edited values.
                    var last = Math.Min(end, row + 4095);
                    for (; row <= last && aggregator._cells < limit; row++)
                    {
                        if (overrides is not null && overrides.TryGetValue(row, out var text))
                        {
                            aggregator.Add(text, info);
                        }
                        else
                        {
                            aggregator.AddEmpty();
                        }
                    }
                    continue;
                }
                var block = await source.GetBlockAsync((int)(row / source.BlockSize), cancellationToken).ConfigureAwait(false);
                var blockEnd = Math.Min(end, Math.Min(sourceRows, block.FirstRow + block.RowCount) - 1);
                var before = row;
                for (; row <= blockEnd && aggregator._cells < limit; row++)
                {
                    if (overrides is not null && overrides.TryGetValue(row, out var text))
                    {
                        aggregator.Add(text, info);
                    }
                    else
                    {
                        aggregator.Add(block, (int)(row - block.FirstRow), column);
                    }
                }
                if (row == before && aggregator._cells < limit)
                {
                    // A short or empty block (the source shrank meanwhile): the rest of the range has no data.
                    break;
                }
            }
        }
        return aggregator.Result();
    }

    private static bool IsDateOnly(ColumnInfo info) =>
        info.NativeType.StartsWith("DATE", StringComparison.OrdinalIgnoreCase)
        && !info.NativeType.StartsWith("DATETIME", StringComparison.OrdinalIgnoreCase);

    /// <summary>DECIMAL as stored (unscaled value and scale), exactly: <c>12345</c> with scale 2 is <c>123.45</c>.</summary>
    private static decimal Scaled(long unscaled, int scale)
    {
        var value = (decimal)unscaled;
        for (var i = 0; i < Math.Clamp(scale, 0, 28); i++)
        {
            value /= 10m;
        }
        return value;
    }

    private void AddNumericText(string text)
    {
        var trimmed = text.Trim();
        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            AddNumber(value);
        }
        else if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            AddDouble(d);
        }
    }

    private void AddDouble(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return;
        }
        if (_exact && Math.Abs(value) < 7.9e27)
        {
            // FLOAT/DOUBLE as the shortest decimal that round-trips (what the grid shows), not the binary expansion.
            var exact = decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
            if (exact != 0 || value == 0)
            {
                AddNumber(exact);
                return;
            }
            // Below decimal's smallest step (about 1e-28) the value would count as 0.
        }
        _exact = false;
        AddApprox(value);
    }

    private void AddNumber(decimal value)
    {
        if (_exact)
        {
            try
            {
                _sum += value;
                _min = _numeric == 0 ? value : Math.Min(_min, value);
                _max = _numeric == 0 ? value : Math.Max(_max, value);
            }
            catch (OverflowException)
            {
                _exact = false;
            }
        }
        AddApprox((double)value);
    }

    private void AddApprox(double value)
    {
        _numeric++;
        _sumD += value;
        _minD = Math.Min(_minD, value);
        _maxD = Math.Max(_maxD, value);
    }

    private void AddDate(DateTime value, bool dateOnly)
    {
        _datesOnly &= dateOnly;
        _minDate = _minDate is { } min && min <= value ? min : value;
        _maxDate = _maxDate is { } max && max >= value ? max : value;
    }
}
