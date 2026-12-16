using System.Globalization;
using Eunomia.Engine.Results;

namespace Eunomia.UI.Controls.Grid.Tests;

/// <summary>Status bar aggregates of the selected cells (roadmap Q.5).</summary>
public sealed class SelectionAggregatorTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static ColumnInfo Col(string type, TypeCategory category, StorageKind storage, int scale = 0) =>
        new("c", type, category, storage, IsPrimaryKey: false, IsNullable: true, Scale: scale);

    private static readonly ColumnInfo IntCol = Col("INT", TypeCategory.Integer, StorageKind.Int64);

    /// <summary>One-column source with one block per <paramref name="blockSize"/> rows.</summary>
    private static MaterializedRowSource Source(ColumnInfo column, int blockSize, params Action<RowBlockBuilder, int>[] cells)
    {
        var schema = new ResultSchema([column]);
        var source = new MaterializedRowSource(schema, blockSize);
        for (var b = 0; b * blockSize < cells.Length; b++)
        {
            var count = Math.Min(blockSize, cells.Length - (b * blockSize));
            var builder = new RowBlockBuilder(schema, b, (long)b * blockSize, count);
            for (var r = 0; r < count; r++)
            {
                cells[(b * blockSize) + r](builder, r);
            }
            source.Append(builder.Build());
        }
        source.Complete();
        return source;
    }

    private static Action<RowBlockBuilder, int> I(long v) => (b, r) => b.SetInt64(r, 0, v);

    private static Action<RowBlockBuilder, int> D(long unscaled) => (b, r) => b.SetDecimalUnscaled(r, 0, unscaled);

    private static Action<RowBlockBuilder, int> F(double v) => (b, r) => b.SetDouble(r, 0, v);

    private static Action<RowBlockBuilder, int> S(string v) => (b, r) => b.SetString(r, 0, v);

    private static Action<RowBlockBuilder, int> T(DateTime v) => (b, r) => b.SetDateTime(r, 0, v);

    private static readonly Action<RowBlockBuilder, int> Null = (b, r) => b.SetNull(r, 0);

    private static Task<SelectionAggregates> All(IRowSource source, IReadOnlyDictionary<long, string?>? overrides = null, long limit = SelectionAggregator.DefaultLimit, long? end = null) =>
        SelectionAggregator.ComputeAsync(source, [(0, end ?? (source.RowCount.Count - 1))], 0, overrides, limit, TestContext.Current.CancellationToken);

    [Fact]
    public async Task IntegersSumAverageMinMaxAndNullIsIgnored()
    {
        var source = Source(IntCol, 2, I(5), Null, I(-3), I(10), Null);

        var a = await All(source);

        Assert.Equal(3, a.Count);
        Assert.Equal(3, a.NumericCount);
        Assert.True(a.IsExact);
        Assert.Equal(12m, a.Sum);
        Assert.Equal(4m, a.Average);
        Assert.Equal(-3m, a.Min);
        Assert.Equal(10m, a.Max);
        Assert.Equal(5, a.CellsRead);
        Assert.False(a.IsPartial);
        Assert.Equal("Count: 3   Sum: 12   Avg: 4   Min: -3   Max: 10", a.Format(Inv));
    }

    [Fact]
    public async Task DecimalIsExact()
    {
        var source = Source(Col("DECIMAL(10,2)", TypeCategory.Real, StorageKind.Decimal, scale: 2), 4, D(10), D(20), D(-5), D(12345));

        var a = await All(source);

        Assert.Equal(123.70m, a.Sum);
        Assert.Equal(-0.05m, a.Min);
        Assert.Equal(123.45m, a.Max);
        Assert.Equal(30.925m, a.Average);
        Assert.Equal("Count: 4   Sum: 123.7   Avg: 30.925   Min: -0.05   Max: 123.45", a.Format(Inv));
    }

    [Fact]
    public async Task DoubleAddsAsShownNotAsBinary()
    {
        var source = Source(Col("DOUBLE", TypeCategory.Real, StorageKind.Double), 8, F(0.1), F(0.2), F(double.NaN));

        var a = await All(source);

        Assert.True(a.IsExact);
        Assert.Equal(0.3m, a.Sum);
        Assert.Equal(3, a.Count);
        Assert.Equal(2, a.NumericCount);
    }

    [Fact]
    public async Task FloatAddsAsTheGridShowsIt()
    {
        // FLOAT 0.1 is read as the double 0.10000000149011612; the grid shows 0.1.
        var source = Source(Col("FLOAT", TypeCategory.Real, StorageKind.Double), 8, F((float)0.1), F((float)0.2));

        var a = await All(source);

        Assert.True(a.IsExact);
        Assert.Equal(0.3m, a.Sum);
        Assert.Equal(0.1m, a.Min);
        Assert.Equal(0.2m, a.Max);
    }

    [Fact]
    public async Task DoubleBelowDecimalPrecisionIsNotCountedAsZero()
    {
        var source = Source(Col("DOUBLE", TypeCategory.Real, StorageKind.Double), 8, F(1e-30), F(2e-30));

        var a = await All(source);

        Assert.False(a.IsExact);
        Assert.Equal(2, a.NumericCount);
    }

    [Fact]
    public async Task WideDecimalAsTextIsNumeric()
    {
        var source = Source(Col("DECIMAL(30,4)", TypeCategory.Real, StorageKind.String, scale: 4), 8,
            S("12345678901234567890.1234"), S("0.0001"));

        var a = await All(source);

        Assert.Equal(12345678901234567890.1235m, a.Sum);
        Assert.Equal(0.0001m, a.Min);
    }

    [Fact]
    public async Task TextAndBitOnlyCount()
    {
        var text = await All(Source(Col("VARCHAR(10)", TypeCategory.Text, StorageKind.String), 8, S("12"), S("abc"), Null));
        var bit = await All(Source(Col("BIT(1)", TypeCategory.Integer, StorageKind.Int64), 8, I(1), I(0), I(1)));

        Assert.Equal(2, text.Count);
        Assert.Equal(0, text.NumericCount);
        Assert.Equal("Count: 2", text.Format(Inv));
        Assert.Equal(3, bit.Count);
        Assert.Equal(0, bit.NumericCount);
    }

    [Fact]
    public async Task DatesGiveMinAndMax()
    {
        var date = await All(Source(Col("DATE", TypeCategory.Temporal, StorageKind.DateTime), 8,
            T(new DateTime(2024, 5, 1)), Null, T(new DateTime(2023, 1, 9)), T(new DateTime(2025, 12, 31))));
        var stamp = await All(Source(Col("DATETIME", TypeCategory.Temporal, StorageKind.DateTime), 8,
            T(new DateTime(2024, 5, 1, 10, 30, 0)), T(new DateTime(2024, 5, 1, 9, 0, 5))));

        Assert.Equal(3, date.Count);
        Assert.Equal(0, date.NumericCount);
        Assert.Equal("Count: 3   Min: 2023-01-09   Max: 2025-12-31", date.Format(Inv));
        Assert.Equal("Count: 2   Min: 2024-05-01 09:00:05   Max: 2024-05-01 10:30:00", stamp.Format(Inv));
    }

    [Fact]
    public async Task EditedCellsAndNewRowsWin()
    {
        var source = Source(IntCol, 2, I(1), I(2), I(3));
        var overrides = new Dictionary<long, string?> { [1] = "20", [2] = null, [3] = "7" };

        // Rows 0..4: 1, 20 (edited), NULL (edited), 7 (new row), empty new row.
        var a = await All(source, overrides, end: 4);

        Assert.Equal(3, a.Count);
        Assert.Equal(28m, a.Sum);
        Assert.Equal(5, a.CellsRead);
    }

    [Fact]
    public async Task SeveralRangesAcrossBlocks()
    {
        var cells = Enumerable.Range(1, 100).Select(i => I(i)).ToArray();
        var source = Source(IntCol, 7, cells);

        var a = await SelectionAggregator.ComputeAsync(source, [(0, 9), (50, 59)], 0, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(20, a.Count);
        Assert.Equal(55m + 555m, a.Sum);
        Assert.Equal(1m, a.Min);
        Assert.Equal(60m, a.Max);
    }

    [Fact]
    public async Task LargeSelectionStopsAtTheLimit()
    {
        var cells = Enumerable.Range(0, 50_000).Select(i => I(i % 10)).ToArray();
        var source = Source(IntCol, 1024, cells);

        var full = await All(source);
        var partial = await All(source, limit: 1_000);

        Assert.Equal(50_000, full.Count);
        Assert.Equal(225_000m, full.Sum);
        Assert.Equal(4.5m, full.Average);
        Assert.True(partial.IsPartial);
        Assert.Equal(1_000, partial.CellsRead);
        Assert.Equal(1_000, partial.Count);
        Assert.Equal("Count: 1,000+   Sum: 4,500   Avg: 4.5   Min: 0   Max: 9   (first 1,000 cells)", partial.Format(Inv));
    }

    [Fact]
    public async Task CancellationStops()
    {
        var source = Source(IntCol, 2, I(1), I(2), I(3));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SelectionAggregator.ComputeAsync(source, [(0, 2)], 0, cancellationToken: cts.Token));
    }

    [Fact]
    public void DecimalOverflowFallsBackToDouble()
    {
        var column = Col("DECIMAL(65,0)", TypeCategory.Real, StorageKind.String);
        var agg = new SelectionAggregator();

        agg.Add("79228162514264337593543950335", column);
        agg.Add("79228162514264337593543950335", column);
        agg.Add("1e40", column);
        var a = agg.Result();

        Assert.False(a.IsExact);
        Assert.Null(a.Average);
        Assert.Equal(3, a.NumericCount);
        Assert.Equal(1e40, a.MaxApprox, 1e26);
        Assert.Matches(@"^Count: 3   Sum: 1\.0+\d*E\+40   Avg: ", a.Format(Inv));
    }

    [Fact]
    public void EditedTextIsReadWithTheColumnType()
    {
        var agg = new SelectionAggregator();
        agg.Add(" 2.5 ", Col("DECIMAL(5,1)", TypeCategory.Real, StorageKind.Decimal, scale: 1));
        agg.Add("NOW()", Col("DECIMAL(5,1)", TypeCategory.Real, StorageKind.Decimal, scale: 1));
        agg.Add("2024-02-03", Col("DATE", TypeCategory.Temporal, StorageKind.DateTime));
        agg.AddEmpty();
        var a = agg.Result();

        Assert.Equal(3, a.Count);
        Assert.Equal(1, a.NumericCount);
        Assert.Equal(2.5m, a.Sum);
        Assert.Equal(new DateTime(2024, 2, 3), a.MinDate);
        Assert.Equal(4, a.CellsRead);
    }
}
