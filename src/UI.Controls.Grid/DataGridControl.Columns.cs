using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Eunomia.Engine.Results;

namespace Eunomia.UI.Controls.Grid;

public sealed partial class DataGridControl
{
    /// <summary>Left click on a header (outside the resize margin), with the modifiers.</summary>
    public event EventHandler<GridHeaderEventArgs>? HeaderClicked;

    /// <summary>Right click on a header (columns menu in the Data tab).</summary>
    public event EventHandler<GridHeaderEventArgs>? HeaderContextRequested;

    private IReadOnlyDictionary<int, GridSortIndicator> _sortIndicators = new Dictionary<int, GridSortIndicator>();

    /// <summary>
    /// Sort indicators per column: ▲ or ▼ and the position in the ORDER BY as a superscript (¹²³…⁹, ⁺ from the 10th on),
    /// as in HeidiSQL (appendix D B7).
    /// </summary>
    public IReadOnlyDictionary<int, GridSortIndicator> SortIndicators
    {
        get => _sortIndicators;
        set
        {
            _sortIndicators = value ?? new Dictionary<int, GridSortIndicator>();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// Automatic width (section 4.4): the maximum of the header and up to 100 rows around <paramref name="aroundRow"/>,
    /// capped at 300 px. Measuring runs in the background.
    /// </summary>
    public async Task AutoSizeColumnsAsync(long aroundRow)
    {
        if (_source is null || _cells is null)
        {
            return;
        }
        var source = _source;
        var estimator = new TextWidthEstimator(_typeface, _fontSize);
        var bold = new TextWidthEstimator(_boldTypeface, _fontSize);
        var first = Math.Max(0, Math.Min(aroundRow - 50, source.RowCount.Count - 100));
        var count = (int)Math.Min(100, source.RowCount.Count - first);
        if (count > 0)
        {
            await source.RequestRangeAsync(first, count).ConfigureAwait(true);
        }
        if (!ReferenceEquals(source, _source))
        {
            return;
        }
        var cells = _cells;
        var schema = source.Schema;
        var headers = Enumerable.Range(0, schema.Count).Select(c => HeaderText(c)).ToArray();
        var sorted = _sortIndicators.Keys.ToHashSet();
        var widths = await Task.Run(() =>
        {
            var result = new double[schema.Count];
            for (var c = 0; c < schema.Count; c++)
            {
                var measure = schema[c].IsPrimaryKey ? bold : estimator;
                var w = measure.Measure(headers[c]) + (schema[c].IsPrimaryKey ? 14 : 0) + (sorted.Contains(c) ? 18 : 0);
                for (var r = first; r < first + count; r++)
                {
                    var block = (int)(r / source.BlockSize);
                    if (cells.TryGet(block, c, formatIfResident: true, out var texts))
                    {
                        w = Math.Max(w, measure.Measure(texts[(int)(r - ((long)block * source.BlockSize))]));
                    }
                }
                result[c] = Math.Min(MaxAutoColumnWidth, Math.Ceiling(w + (2 * CellPadding) + 2));
            }
            return result;
        }).ConfigureAwait(true);
        if (!ReferenceEquals(source, _source))
        {
            return;
        }
        Columns.SetWidths(widths);
        _textCache.Clear();
        ClearHeaderCache();
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DrawHeader(DrawingContext context, Rect bounds, int firstColumn, int lastColumn)
    {
        var p = _palette;
        var height = HeaderHeight;
        context.FillRectangle(p.Header, new Rect(0, 0, bounds.Width, height));
        using (context.PushClip(new Rect(RowNumberWidth, 0, Math.Max(0, bounds.Width - RowNumberWidth), height)))
        {
            for (var c = firstColumn; c <= lastColumn; c++)
            {
                var x = RowNumberWidth + Columns.OffsetOf(c) - _scrollX;
                var width = Columns.WidthOf(c);
                var info = _source!.Schema[c];
                var textLeft = x + CellPadding;
                if (info.IsPrimaryKey)
                {
                    DrawKeyIcon(context, new Point(textLeft, (height / 2) - 4));
                    textLeft += 12;
                }
                var sortWidth = 0.0;
                if (_sortIndicators.TryGetValue(c, out var indicator))
                {
                    var glyph = SortGlyph(indicator);
                    sortWidth = glyph.WidthIncludingTrailingWhitespace + 2;
                    glyph.Draw(context, new Point(x + width - CellPadding - glyph.WidthIncludingTrailingWhitespace, (height - glyph.Height) / 2));
                }
                var header = HeaderLayout(c, width - (textLeft - x) - CellPadding - sortWidth);
                header.Number.Draw(context, new Point(textLeft, (height - header.Number.Height) / 2));
                header.Name.Draw(context, new Point(textLeft + header.Number.WidthIncludingTrailingWhitespace, (height - header.Name.Height) / 2));
                var line = Math.Floor(x + width) - 0.5;
                context.DrawLine(p.GridLine, new Point(line, 0), new Point(line, height));
            }
        }
        context.DrawLine(p.GridLine, new Point(0, height - 0.5), new Point(bounds.Width, height - 0.5));
    }

    private void DrawKeyIcon(DrawingContext context, Point origin)
    {
        // Simple drawn key (our own icon, not Icons8): ring + shaft.
        var pen = _keyPen ??= new ImmutablePen(_palette.KeyIcon, 1.5);
        context.DrawEllipse(null, pen, new Rect(origin.X, origin.Y, 6, 6));
        context.DrawLine(pen, new Point(origin.X + 5, origin.Y + 5), new Point(origin.X + 10, origin.Y + 10));
        context.DrawLine(pen, new Point(origin.X + 8, origin.Y + 8), new Point(origin.X + 9.5, origin.Y + 6.5));
    }

    private HeaderLayouts HeaderLayout(int column, double maxWidth)
    {
        if (_headerCache.TryGetValue(column, out var cached))
        {
            if (cached.MaxWidth == maxWidth)
            {
                return cached;
            }
            cached.Number.Dispose();
            cached.Name.Dispose();
        }
        var info = _source!.Schema[column];
        var number = new Avalonia.Media.TextFormatting.TextLayout((column + 1).ToString(CultureInfo.InvariantCulture) + " ", _typeface, _fontSize, _palette.Muted, maxLines: 1);
        var name = new Avalonia.Media.TextFormatting.TextLayout(
            info.Name,
            info.IsPrimaryKey ? _boldTypeface : _typeface,
            _fontSize,
            _palette.HeaderText,
            textTrimming: TextTrimming.CharacterEllipsis,
            maxWidth: Math.Max(1, maxWidth - number.WidthIncludingTrailingWhitespace),
            maxLines: 1);
        var layout = new HeaderLayouts(number, name, maxWidth);
        _headerCache[column] = layout;
        return layout;
    }

    private void ClearHeaderCache()
    {
        foreach (var h in _headerCache.Values)
        {
            h.Number.Dispose();
            h.Name.Dispose();
        }
        _headerCache.Clear();
        foreach (var g in _sortGlyphCache.Values)
        {
            g.Dispose();
        }
        _sortGlyphCache.Clear();
    }

    private static readonly string[] Superscripts = ["¹", "²", "³", "⁴", "⁵", "⁶", "⁷", "⁸", "⁹"];

    /// <summary>▲ or ▼ with the position as a superscript; ⁺ from the 10th column on.</summary>
    private Avalonia.Media.TextFormatting.TextLayout SortGlyph(GridSortIndicator indicator)
    {
        var text = (indicator.Descending ? "▼" : "▲") + (indicator.Position >= 1 && indicator.Position <= 9 ? Superscripts[indicator.Position - 1] : "⁺");
        if (!_sortGlyphCache.TryGetValue(text, out var layout))
        {
            layout = new Avalonia.Media.TextFormatting.TextLayout(text, _typeface, _fontSize, _palette.HeaderText, maxLines: 1);
            _sortGlyphCache[text] = layout;
        }
        return layout;
    }

    private string HeaderText(int column) => $"{column + 1} {_source!.Schema[column].Name}";

    private int ColumnBorderAt(double x)
    {
        var dataX = x - RowNumberWidth + _scrollX;
        var column = Columns.ColumnAt(dataX);
        if (column < 0)
        {
            return dataX >= Columns.TotalWidth && dataX < Columns.TotalWidth + 4 ? Columns.Count - 1 : -1;
        }
        var right = Columns.OffsetOf(column) + Columns.WidthOf(column);
        if (right - dataX <= 4)
        {
            return column;
        }
        var left = Columns.OffsetOf(column);
        return dataX - left <= 3 && column > 0 ? column - 1 : -1;
    }

    private async Task AutoSizeColumnAsync(int column)
    {
        if (_source is null || _cells is null)
        {
            return;
        }
        var estimator = new TextWidthEstimator(_source.Schema[column].IsPrimaryKey ? _boldTypeface : _typeface, _fontSize);
        var first = Math.Max(0, Selection.FocusedRow - 50);
        var w = estimator.Measure(HeaderText(column)) + (_source.Schema[column].IsPrimaryKey ? 14 : 0);
        for (var r = first; r < Math.Min(SourceRows, first + 100); r++)
        {
            if (GetDisplayText(r, column) is { } text)
            {
                w = Math.Max(w, estimator.Measure(text));
            }
        }
        await Task.Yield();
        Columns.SetWidth(column, Math.Min(MaxAutoColumnWidth, Math.Ceiling(w + (2 * CellPadding) + 2)));
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    private static double[] DefaultWidths(ResultSchema schema)
    {
        var widths = new double[schema.Count];
        for (var c = 0; c < schema.Count; c++)
        {
            widths[c] = schema[c].Storage switch
            {
                StorageKind.Int64 => 70,
                StorageKind.Decimal or StorageKind.Double => 90,
                StorageKind.DateTime => 120,
                _ => 160,
            };
        }
        return widths;
    }

    private sealed record HeaderLayouts(
        Avalonia.Media.TextFormatting.TextLayout Number,
        Avalonia.Media.TextFormatting.TextLayout Name,
        double MaxWidth);
}
