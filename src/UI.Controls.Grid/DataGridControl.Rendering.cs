using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Eunomia.Engine.Results;

namespace Eunomia.UI.Controls.Grid;

public sealed partial class DataGridControl
{
    public override void Render(DrawingContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var bounds = new Rect(Bounds.Size);
        var p = _palette;
        context.FillRectangle(p.Background, bounds);
        if (_source is null || _cells is null || Columns.Count == 0)
        {
            return;
        }

        _syncFormatBudget = SyncFormatBudget;
        _glyphs ??= new GlyphRunFactory(_typeface, _fontSize);
        _boldGlyphs ??= new GlyphRunFactory(_boldTypeface, _fontSize);
        var rowHeight = RowHeight;
        var dataLeft = RowNumberWidth;
        var dataTop = HeaderHeight;
        var visibleRows = (int)Math.Ceiling((bounds.Height - dataTop) / rowHeight);
        var lastRow = Math.Min(RowCount - 1, _topRow + visibleRows - 1);
        var (firstColumn, lastColumn) = Columns.VisibleRange(_scrollX, bounds.Width - dataLeft);
        Prefetch(_topRow, lastRow, firstColumn, lastColumn);

        var schema = _source.Schema;
        var blockSize = _source.BlockSize;
        var sourceRows = SourceRows;
        var focusedRow = Selection.FocusedRow;
        var focusedColumn = Selection.FocusedColumn;
        var hasFocus = IsKeyboardFocusWithin;

        using (context.PushClip(new Rect(dataLeft, dataTop, Math.Max(0, bounds.Width - dataLeft), Math.Max(0, bounds.Height - dataTop))))
        {
            for (var row = _topRow; row <= lastRow; row++)
            {
                var y = dataTop + ((row - _topRow) * rowHeight);
                if (Selection.IsSelected(row))
                {
                    context.FillRectangle(p.SelectedRow, new Rect(dataLeft, y, bounds.Width - dataLeft, rowHeight));
                }
                var block = (int)(row / blockSize);
                var local = (int)(row - ((long)block * blockSize));
                for (var c = firstColumn; c <= lastColumn; c++)
                {
                    var x = dataLeft + Columns.OffsetOf(c) - _scrollX;
                    var width = Columns.WidthOf(c);
                    var info = schema[c];
                    var focused = row == focusedRow && c == focusedColumn;
                    if (focused)
                    {
                        context.FillRectangle(hasFocus ? p.FocusedCell : p.InactiveCell, new Rect(x, y, width, rowHeight));
                    }
                    if (focused && IsEditing)
                    {
                        continue;
                    }

                    string? text;
                    bool isNull;
                    if (Edits.TryGetValue(row, c, out var edited))
                    {
                        isNull = edited.IsNull;
                        text = edited.Text ?? DisplayFormatter.NullText;
                    }
                    else if (row >= sourceRows)
                    {
                        isNull = info.IsNullable;
                        text = isNull ? DisplayFormatter.NullText : string.Empty;
                    }
                    else if (TryGetFormatted(block, c, out var texts))
                    {
                        text = texts[local];
                        // The formatter returns its own constant for NULL; a "(NULL)" text value is another instance.
                        isNull = ReferenceEquals(text, DisplayFormatter.NullText);
                    }
                    else
                    {
                        continue; // Placeholder: no data yet, the cell stays empty until the block arrives.
                    }

                    if (text.Length > 0)
                    {
                        IBrush brush = focused && hasFocus ? p.FocusedText : isNull ? p.NullFor(info.Category) : p.TextFor(info.Category);
                        var typeface = info.IsPrimaryKey ? _boldTypeface : _typeface;
                        var glyphs = info.IsPrimaryKey ? _boldGlyphs! : _glyphs!;
                        _textCache.Draw(context, row, c, text, glyphs, typeface, _fontSize, brush, info.IsNumeric && !isNull, width - (2 * CellPadding), new Point(x + CellPadding, y), rowHeight);
                    }
                    if (Edits.IsModified(row, c))
                    {
                        DrawModifiedMarker(context, x, y);
                    }
                }
            }

            // Grid lines: one per row and one per column.
            var right = Math.Min(bounds.Width, dataLeft + Columns.TotalWidth - _scrollX);
            for (var row = _topRow; row <= lastRow; row++)
            {
                var y = Math.Floor(dataTop + ((row - _topRow + 1) * rowHeight)) - 0.5;
                context.DrawLine(p.GridLine, new Point(dataLeft, y), new Point(right, y));
            }
            var bottom = Math.Min(bounds.Height, dataTop + ((lastRow - _topRow + 1) * rowHeight));
            for (var c = firstColumn; c <= lastColumn; c++)
            {
                var x = Math.Floor(dataLeft + Columns.OffsetOf(c) + Columns.WidthOf(c) - _scrollX) - 0.5;
                context.DrawLine(p.GridLine, new Point(x, dataTop), new Point(x, bottom));
            }
        }

        DrawHeader(context, bounds, firstColumn, lastColumn);
        DrawRowNumbers(context, bounds, lastRow);
        if (_autoScroll.IsActive)
        {
            DrawAutoScrollMarker(context);
        }
        _textCache.EndFrame();
        LastRenderEndTimestamp = Stopwatch.GetTimestamp();
        LastRenderTime = Stopwatch.GetElapsedTime(started, LastRenderEndTimestamp);
    }

    private bool TryGetFormatted(int block, int column, out string[] texts)
    {
        if (_cells!.TryGet(block, column, formatIfResident: false, out var cached))
        {
            texts = cached;
            return true;
        }
        if (_syncFormatBudget > 0 && _cells.TryGet(block, column, formatIfResident: true, out cached))
        {
            _syncFormatBudget--;
            texts = cached;
            return true;
        }
        texts = [];
        return false;
    }

    /// <summary>Asks the source for the visible area + 2 screens above and below (section 11.3) and for formatting the visible columns.</summary>
    private void Prefetch(long firstRow, long lastRow, int firstColumn, int lastColumn)
    {
        if (_source is null || _cells is null || lastRow < firstRow)
        {
            return;
        }
        var screen = Math.Max(1, lastRow - firstRow + 1);
        var inside = firstRow >= _prefetchFrom && lastRow <= _prefetchTo
            && firstColumn >= _prefetchFirstColumn && lastColumn <= _prefetchLastColumn;
        // Requests again when the visible area gets within one screen of the edge of the requested window.
        var nearEdge = (firstRow - _prefetchFrom < screen && _prefetchFrom > 0)
            || (_prefetchTo - lastRow < screen && _prefetchTo < SourceRows - 1);
        if (inside && !nearEdge)
        {
            return;
        }
        var from = Math.Max(0, firstRow - (2 * screen));
        var to = Math.Min(SourceRows - 1, lastRow + (2 * screen));
        if (to < from)
        {
            return;
        }
        _prefetchFrom = from;
        _prefetchTo = to;
        _prefetchFirstColumn = firstColumn;
        _prefetchLastColumn = lastColumn;
        _ = _source.RequestRangeAsync(from, (int)(to - from + 1));
        var columns = new int[lastColumn - firstColumn + 1];
        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] = firstColumn + i;
        }
        _cells.Prefetch((int)(from / _source.BlockSize), (int)(to / _source.BlockSize), columns);
    }

    private void OnDataArrived(object? sender, EventArgs e)
    {
        if (_invalidatePosted)
        {
            return;
        }
        _invalidatePosted = true;
        Dispatcher.Post(() =>
        {
            _invalidatePosted = false;
            if (_source is { } source && source.RowCount.Count != _lastRowCount)
            {
                // New rows streaming in (Next, Show all, query): the scrollbar, the # column and, on the first arrival, the
                // automatic widths and the focus follow.
                var first = _lastRowCount == 0;
                // The new rows stay after the source rows: their keys (and the focus on one) move with the source.
                var delta = source.RowCount.Count - _lastRowCount;
                var focusedInserted = Edits.InsertedRows > 0 && Selection.FocusedRow >= _lastRowCount;
                var editingInserted = Edits.InsertedRows > 0 && IsEditing && _editRow >= _lastRowCount;
                Edits.ShiftInsertedRows(_lastRowCount, source.RowCount.Count);
                if (focusedInserted)
                {
                    Selection.Focus(Selection.FocusedRow + delta, Selection.FocusedColumn);
                }
                if (editingInserted)
                {
                    // The open editor follows its row, or EndEdit would drop the typed value (another row is pending).
                    _editRow += delta;
                    InvalidateArrange();
                }
                _lastRowCount = source.RowCount.Count;
                UpdateRowNumberWidth();
                if (first)
                {
                    if (Selection.FocusedRow < 0)
                    {
                        Selection.Focus(0, 0);
                    }
                    PendingAutoSize = AutoSizeColumnsAsync(0);
                }
                ScrollChanged?.Invoke(this, EventArgs.Empty);
            }
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private void DrawRowNumbers(DrawingContext context, Rect bounds, long lastRow)
    {
        var p = _palette;
        var area = new Rect(0, HeaderHeight, RowNumberWidth, Math.Max(0, bounds.Height - HeaderHeight));
        if (_sessionBrush is { } session)
        {
            // Session colour: a soft tint on the # column and a bar with the full colour on the left.
            _sessionTint ??= new ImmutableSolidColorBrush(Common.Theming.ColorMath.SessionTint(_sessionColor, p.RowNumberArgb));
            context.FillRectangle(_sessionTint, area);
            context.FillRectangle(session, new Rect(0, HeaderHeight, 3, area.Height));
        }
        else
        {
            context.FillRectangle(p.RowNumberBackground, area);
        }
        IBrush textBrush = p.Muted;
        Span<char> text = stackalloc char[32];
        for (var row = _topRow; row <= lastRow; row++)
        {
            var y = HeaderHeight + ((row - _topRow) * RowHeight);
            (row + 1).TryFormat(text, out var length, "N0", Culture);
            _textCache.Draw(context, row, RowNumberColumn, text[..length], _glyphs!, _typeface, _fontSize, textBrush, true, RowNumberWidth - (2 * CellPadding), new Point(CellPadding, y), RowHeight);
        }
        context.DrawLine(p.GridLine, new Point(RowNumberWidth - 0.5, 0), new Point(RowNumberWidth - 0.5, bounds.Height));
    }

    private void DrawModifiedMarker(DrawingContext context, double x, double y)
    {
        // Red triangle in the top-left corner (section 5.6): one geometry, moved to each cell.
        if (_modifiedMarker is null)
        {
            _modifiedMarker = new StreamGeometry();
            using var g = _modifiedMarker.Open();
            g.BeginFigure(new Point(1, 1), true);
            g.LineTo(new Point(7, 1));
            g.LineTo(new Point(1, 7));
            g.EndFigure(true);
        }
        using (context.PushTransform(Matrix.CreateTranslation(x, y)))
        {
            context.DrawGeometry(_palette.Modified, null, _modifiedMarker);
        }
    }
}
