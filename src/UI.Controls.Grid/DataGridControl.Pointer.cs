using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Eunomia.UI.Controls.Common.Input;

namespace Eunomia.UI.Controls.Grid;

public sealed partial class DataGridControl
{
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (_autoScroll.IsActive)
        {
            // With free scroll active, any click just ends it.
            StopAutoScroll(e.Pointer);
            e.Handled = true;
            return;
        }
        if (_source is not null && point.Properties.IsMiddleButtonPressed)
        {
            StartAutoScroll(point.Position, e.Pointer);
            e.Handled = true;
            return;
        }
        if (_source is null)
        {
            return;
        }
        var pos = point.Position;
        if (point.Properties.IsRightButtonPressed)
        {
            if (pos.Y < HeaderHeight)
            {
                // Right button on the header: columns menu (appendix D B7).
                var headerColumn = Columns.ColumnAt(pos.X - RowNumberWidth + _scrollX);
                HeaderContextRequested?.Invoke(this, new GridHeaderEventArgs(headerColumn, e.KeyModifiers));
                e.Handled = true;
                return;
            }
            // Right button on a cell: focuses it (keeps the selection if the row was already selected) and lets the menu open.
            var rightColumn = Columns.ColumnAt(pos.X - RowNumberWidth + _scrollX);
            var rightRow = _topRow + (long)((pos.Y - HeaderHeight) / RowHeight);
            if (rightRow < RowCount && rightColumn >= 0 && pos.X >= RowNumberWidth)
            {
                Focus();
                MoveTo(rightRow, rightColumn, Selection.IsSelected(rightRow) ? SelectMode.FocusOnly : SelectMode.Replace);
            }
            return;
        }
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }
        if (pos.Y < HeaderHeight)
        {
            var border = ColumnBorderAt(pos.X);
            if (border >= 0)
            {
                if (e.ClickCount == 2)
                {
                    _ = AutoSizeColumnAsync(border);
                }
                else
                {
                    _resizeColumn = border;
                    _resizeStartX = pos.X;
                    _resizeStartWidth = Columns.WidthOf(border);
                    e.Pointer.Capture(this);
                }
            }
            else if (pos.X >= RowNumberWidth && Columns.ColumnAt(pos.X - RowNumberWidth + _scrollX) is var headerColumn and >= 0)
            {
                // Click on the header: the grid's user decides (server-side sorting in the Data tab, appendix D B7).
                HeaderClicked?.Invoke(this, new GridHeaderEventArgs(headerColumn, e.KeyModifiers));
            }
            e.Handled = true;
            return;
        }

        if (IsEditing)
        {
            EndEdit(commit: true);
        }
        Focus();
        var column = Columns.ColumnAt(pos.X - RowNumberWidth + _scrollX);
        var row = _topRow + (long)((pos.Y - HeaderHeight) / RowHeight);
        if (row >= RowCount || column < 0 || pos.X < RowNumberWidth)
        {
            // Click on empty space saves the pending row (section 4.4).
            _ = CommitPendingAsync();
            e.Handled = true;
            return;
        }
        var mode = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? SelectMode.Extend
            : PlatformKeys.IsCommand(e.KeyModifiers) ? SelectMode.Toggle
            : SelectMode.Replace;
        MoveTo(row, column, mode);
        if (e.ClickCount == 2)
        {
            _ = BeginEditAsync();
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_autoScroll.IsActive)
        {
            var p = e.GetPosition(this);
            _autoScroll.Move(p.X, p.Y);
            return;
        }
        if (_resizeColumn >= 0)
        {
            Columns.SetWidth(_resizeColumn, _resizeStartWidth + e.GetPosition(this).X - _resizeStartX);
            InvalidateVisual();
            ScrollChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        var pos = e.GetPosition(this);
        Cursor = pos.Y < HeaderHeight && ColumnBorderAt(pos.X) >= 0 ? ResizeCursor : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_autoScroll.IsActive && e.InitialPressMouseButton == MouseButton.Middle)
        {
            // Press and drag: stops on release. Press and release without moving: stays active until the next click.
            if (_autoScroll.Release())
            {
                // Stays active. Avalonia releases the capture after this event; it is captured again right after,
                // to receive the moves even outside the grid.
                var pointer = e.Pointer;
                Dispatcher.Post(() =>
                {
                    if (_autoScroll.IsActive)
                    {
                        pointer.Capture(this);
                    }
                }, DispatcherPriority.Input);
            }
            else
            {
                StopAutoScroll(e.Pointer);
            }
            e.Handled = true;
            return;
        }
        if (_resizeColumn >= 0)
        {
            _resizeColumn = -1;
            e.Pointer.Capture(null);
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        // Switching window or control ends the free scroll (pointer capture is no use as a signal:
        // Avalonia releases it whenever the button is released).
        if (_autoScroll.IsActive && !IsKeyboardFocusWithin)
        {
            StopAutoScroll(null);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var notches = e.Delta.Y;
        if (PlatformKeys.IsCommand(e.KeyModifiers))
        {
            FontSize += WholeSteps(ref _zoomWheel, notches, WheelKind.Zoom);
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            // Alt+wheel changes row.
            MoveTo(Selection.FocusedRow - WholeSteps(ref _rowWheel, notches, WheelKind.Row), Selection.FocusedColumn, SelectMode.Replace);
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
        {
            ScrollX -= (e.Delta.X != 0 ? e.Delta.X : notches) * 60;
        }
        else
        {
            TopRow -= WholeSteps(ref _scrollWheel, notches * 3, WheelKind.Scroll);
        }
        e.Handled = true;
    }

    private enum WheelKind
    {
        Scroll,
        Row,
        Zoom,
    }

    private double _scrollWheel;
    private double _rowWheel;
    private double _zoomWheel;
    private WheelKind _lastWheel;

    /// <summary>
    /// Whole steps in <paramref name="amount"/> plus what was left over from earlier events (precision touchpads send
    /// fractions of a notch); the remainder is kept for the next event and forgotten when the gesture changes kind or direction.
    /// </summary>
    private long WholeSteps(ref double accumulated, double amount, WheelKind kind)
    {
        if (kind != _lastWheel)
        {
            _scrollWheel = _rowWheel = _zoomWheel = 0;
            _lastWheel = kind;
        }
        if (Math.Sign(accumulated) != Math.Sign(amount))
        {
            accumulated = 0;
        }
        accumulated += amount;
        // A small tolerance so ten 0.1 deltas make a whole step despite rounding.
        var steps = (long)Math.Truncate(accumulated + (Math.Sign(accumulated) * 1e-9));
        accumulated -= steps;
        return steps;
    }

    private void StartAutoScroll(Point origin, IPointer pointer)
    {
        if (IsEditing)
        {
            EndEdit(commit: true);
        }
        Focus();
        _autoScroll.Start(origin.X, origin.Y);
        pointer.Capture(this);
        Cursor = AutoScrollCursor;
        _lastAutoScrollFrame = TimeSpan.Zero;
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAutoScrollFrame);
        InvalidateVisual();
    }

    private void StopAutoScroll(IPointer? pointer)
    {
        _autoScroll.Stop();
        if (pointer?.Captured == this)
        {
            pointer.Capture(null);
        }
        Cursor = Cursor.Default;
        InvalidateVisual();
    }

    /// <summary>One free-scroll step per frame, with the real time between frames.</summary>
    private void OnAutoScrollFrame(TimeSpan now)
    {
        if (!_autoScroll.IsActive)
        {
            return;
        }
        var seconds = _lastAutoScrollFrame == TimeSpan.Zero ? 0 : (now - _lastAutoScrollFrame).TotalSeconds;
        _lastAutoScrollFrame = now;
        ApplyAutoScroll(Math.Min(seconds, 0.1));
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAutoScrollFrame);
    }

    /// <summary>Applies <paramref name="seconds"/> of free scroll (public for tests).</summary>
    public void ApplyAutoScroll(double seconds)
    {
        var (rows, pixels) = _autoScroll.Step(seconds, RowHeight);
        if (rows != 0)
        {
            TopRow += rows;
        }
        if (pixels != 0)
        {
            ScrollX += pixels;
        }
    }

    private void DrawAutoScrollMarker(DrawingContext context)
    {
        // Origin marker: a circle with four arrows (our own drawing).
        var (x, y) = _autoScroll.Origin;
        var p = _palette;
        var pen = new ImmutablePen(p.HeaderText, 1);
        context.DrawEllipse(p.Header, pen, new Point(x, y), 13, 13);
        context.DrawEllipse(p.HeaderText, null, new Point(x, y), 2, 2);
        void Arrow(double dx, double dy)
        {
            var tip = new Point(x + (dx * 10), y + (dy * 10));
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(tip, true);
                g.LineTo(new Point(tip.X - (dx * 4) - (dy * 3.5), tip.Y - (dy * 4) - (dx * 3.5)));
                g.LineTo(new Point(tip.X - (dx * 4) + (dy * 3.5), tip.Y - (dy * 4) + (dx * 3.5)));
                g.EndFigure(true);
            }
            context.DrawGeometry(p.HeaderText, null, geometry);
        }
        Arrow(0, -1);
        Arrow(0, 1);
        Arrow(-1, 0);
        Arrow(1, 0);
    }
}
