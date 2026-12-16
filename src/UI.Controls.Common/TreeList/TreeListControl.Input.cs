using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Eunomia.UI.Controls.Common.Icons;
using Eunomia.UI.Controls.Common.Input;

namespace Eunomia.UI.Controls.Common.TreeList;

public sealed partial class TreeListControl
{
    private void SetFocus(TreeListNode? value, bool select, bool extend = false, bool toggle = false)
    {
        var focusChanged = !ReferenceEquals(_focused, value);
        _focused = value;
        if (select)
        {
            if (toggle && value is not null)
            {
                if (!_selected.Remove(value))
                {
                    _selected.Add(value);
                }
                _anchor = value;
            }
            else if (extend && value is not null && _anchor is not null && _visible.IndexOf(_anchor) is var from and >= 0)
            {
                var to = _visible.IndexOf(value);
                _selected.Clear();
                for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                {
                    _selected.Add(_visible[i]);
                }
            }
            else
            {
                _selected.Clear();
                if (value is not null)
                {
                    _selected.Add(value);
                }
                _anchor = value;
            }
        }
        if (value is not null)
        {
            ExpandParents(value);
            EnsureVisible(value);
        }
        InvalidateVisual();
        if (focusChanged)
        {
            FocusedNodeChanged?.Invoke(this, EventArgs.Empty);
        }
        if (select)
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private int RowAt(double y)
    {
        var top = ShowHeader ? HeaderHeight : 0;
        if (y < top)
        {
            return -1;
        }
        var row = _topRow + (int)((y - top) / RowHeight);
        return row < _visible.Count ? row : -1;
    }

    private int ColumnBoundaryAt(double x)
    {
        var edge = -_scrollX;
        for (var c = 0; c < Columns.Count; c++)
        {
            if (!Columns[c].Visible)
            {
                continue;
            }
            edge += Columns[c].Width;
            if (Math.Abs(x - edge) <= 3)
            {
                return c;
            }
        }
        return -1;
    }

    private int ColumnAt(double x)
    {
        var edge = -_scrollX;
        for (var c = 0; c < Columns.Count; c++)
        {
            if (!Columns[c].Visible)
            {
                continue;
            }
            if (x < edge + Columns[c].Width)
            {
                return c;
            }
            edge += Columns[c].Width;
        }
        return -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        if (ShowHeader && point.Y < HeaderHeight)
        {
            if (props.IsRightButtonPressed)
            {
                HeaderContextRequested?.Invoke(this, point);
                e.Handled = true;
                return;
            }
            var boundary = ColumnBoundaryAt(point.X);
            if (boundary >= 0)
            {
                _resizingColumn = boundary;
                _resizeStartX = point.X;
                _resizeStartWidth = Columns[boundary].Width;
                e.Pointer.Capture(this);
            }
            else if (ColumnAt(point.X) is var column and >= 0)
            {
                SortBy(column, column == _sortColumn && !_sortDescending);
            }
            e.Handled = true;
            return;
        }
        var row = RowAt(point.Y);
        if (row < 0)
        {
            return;
        }
        var node = _visible[row];
        var glyphLeft = (node.Depth * Indent) + 2 - _scrollX;
        if (node.Children.Count > 0 && point.X >= glyphLeft && point.X < glyphLeft + 14 && props.IsLeftButtonPressed)
        {
            Expand(node, !node.IsExpanded);
            e.Handled = true;
            return;
        }
        if (MultiSelect && props.IsRightButtonPressed && _selected.Contains(node))
        {
            // Right click on an already selected row keeps the selection (for the context menu).
            SetFocus(node, select: false);
        }
        else if (MultiSelect)
        {
            SetFocus(node, select: true, extend: e.KeyModifiers.HasFlag(KeyModifiers.Shift), toggle: PlatformKeys.IsCommand(e.KeyModifiers));
        }
        else
        {
            FocusedNode = node;
        }
        if (e.ClickCount == 2 && props.IsLeftButtonPressed)
        {
            if (node.IsGroup && node.Children.Count > 0)
            {
                Expand(node, !node.IsExpanded);
            }
            else
            {
                NodeActivated?.Invoke(this, node);
            }
            e.Handled = true;
            return;
        }
        if (props.IsLeftButtonPressed && AllowDrag)
        {
            _pressPoint = point;
            _pressNode = node;
        }
        e.Handled = !props.IsRightButtonPressed;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_resizingColumn >= 0)
        {
            var column = Columns[_resizingColumn];
            column.Width = Math.Max(column.MinWidth, _resizeStartWidth + point.X - _resizeStartX);
            InvalidateVisual();
            return;
        }
        Cursor = ShowHeader && point.Y < HeaderHeight && ColumnBoundaryAt(point.X) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : null;
        if (_pressPoint is { } start && _pressNode is not null && _dragNode is null
            && (Math.Abs(point.X - start.X) > DragThreshold || Math.Abs(point.Y - start.Y) > DragThreshold))
        {
            _dragNode = _pressNode;
            e.Pointer.Capture(this);
        }
        if (_dragNode is not null)
        {
            var row = RowAt(point.Y);
            var target = row >= 0 ? _visible[row] : null;
            _dropOnRoot = target is null;
            _dropTarget = target is not null && !ReferenceEquals(target, _dragNode) ? target : null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_resizingColumn >= 0)
        {
            _resizingColumn = -1;
            e.Pointer.Capture(null);
            return;
        }
        if (_dragNode is not null)
        {
            var source = _dragNode;
            var target = _dropTarget;
            var root = _dropOnRoot;
            _dragNode = null;
            _dropTarget = null;
            _dropOnRoot = false;
            e.Pointer.Capture(null);
            InvalidateVisual();
            if (target is not null || root)
            {
                DropRequested?.Invoke(this, new TreeListDropEventArgs(source, target));
            }
        }
        _pressPoint = null;
        _pressNode = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            ScrollX -= e.Delta.Y * 40;
        }
        else
        {
            TopRow -= (int)Math.Round(e.Delta.Y * 3);
        }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _editor is not null)
        {
            return;
        }
        var index = _focused is null ? -1 : _visible.IndexOf(_focused);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Down:
                MoveTo(index + 1, shift);
                break;
            case Key.Up:
                MoveTo(Math.Max(0, index - 1), shift);
                break;
            case Key.Home:
                MoveTo(0, shift);
                break;
            case Key.End:
                MoveTo(_visible.Count - 1, shift);
                break;
            case Key.PageDown:
                MoveTo(index + ViewportRows - 1, shift);
                break;
            case Key.PageUp:
                MoveTo(Math.Max(0, index - ViewportRows + 1), shift);
                break;
            case Key.A when MultiSelect && PlatformKeys.Normalize(e.KeyModifiers) == KeyModifiers.Control:
                SelectAll();
                break;
            case Key.Right or Key.Add when _focused is not null:
                if (_focused.Children.Count > 0 && !_focused.IsExpanded)
                {
                    Expand(_focused);
                }
                else if (e.Key == Key.Right && _focused.Children.Count > 0)
                {
                    MoveTo(index + 1);
                }
                break;
            case Key.Left or Key.Subtract when _focused is not null:
                if (_focused.IsExpanded)
                {
                    Expand(_focused, false);
                }
                else if (e.Key == Key.Left && _focused.Parent is { } parent)
                {
                    FocusedNode = parent;
                }
                break;
            case Key.Enter when _focused is not null:
                NodeActivated?.Invoke(this, _focused);
                break;
            case Key.F2 when AllowRename && _focused is not null:
                BeginRename();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_editor is not null || string.IsNullOrEmpty(e.Text) || e.Text == "+" || e.Text == "-")
        {
            return;
        }
        // Incremental search on the first column; starts over after 1 s without keys.
        var now = DateTime.UtcNow;
        _search = now - _lastSearchKey > TimeSpan.FromSeconds(1) ? e.Text : _search + e.Text;
        _lastSearchKey = now;
        var start = _focused is null ? 0 : Math.Max(0, _visible.IndexOf(_focused));
        for (var i = 0; i < _visible.Count; i++)
        {
            var node = _visible[(start + i) % _visible.Count];
            if (node[0].StartsWith(_search, StringComparison.CurrentCultureIgnoreCase))
            {
                FocusedNode = node;
                break;
            }
        }
        e.Handled = true;
    }

    private void MoveTo(int index, bool extend = false)
    {
        if (_visible.Count == 0)
        {
            return;
        }
        SetFocus(_visible[Math.Clamp(index, 0, _visible.Count - 1)], select: true, extend: extend && MultiSelect);
    }
}
