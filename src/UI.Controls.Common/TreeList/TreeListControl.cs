using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Eunomia.UI.Controls.Common.Icons;
using Eunomia.UI.Controls.Common.Input;
using Eunomia.UI.Controls.Common.Theming;

namespace Eunomia.UI.Controls.Common.TreeList;

/// <summary>
/// Tree list with columns, drawn in a single visual (like HeidiSQL's VirtualStringTree lists: Session
/// Manager, Host tab, Database tab, helpers). Virtualised per row; header with sorting (click) and draggable
/// widths; background colour per row; tree keyboard; incremental search; in-place rename (F2); drag &amp; drop.
/// </summary>
public sealed partial class TreeListControl : Control, Input.IEditTarget
{
    public const double DefaultRowHeight = 19;
    public const double HeaderHeight = 22;
    public const double Indent = 16;
    private const double CellPadding = 4;
    private const double DragThreshold = 4;

    private readonly List<TreeListNode> _visible = [];
    private readonly Dictionary<(string, bool, uint), FormattedText> _textCache = [];
    private List<TreeListNode> _roots = [];
    private TreeListNode? _focused;
    private readonly HashSet<TreeListNode> _selected = [];
    private TreeListNode? _anchor;
    private int _topRow;
    private double _scrollX;
    private int _sortColumn = 0;
    private bool _sortDescending;
    private Func<TreeListNode, bool>? _filter;
    private Point? _pressPoint;
    private TreeListNode? _pressNode;
    private TreeListNode? _dragNode;
    private TreeListNode? _dropTarget;
    private IBrush _barBrush = Brushes.LightSteelBlue;
    private IBrush _highlightBrush = Brushes.BlanchedAlmond;
    private bool _dropOnRoot;
    private int _resizingColumn = -1;
    private double _resizeStartX;
    private double _resizeStartWidth;
    private TextBox? _editor;
    private TreeListNode? _editing;
    private string _search = string.Empty;
    private DateTime _lastSearchKey;

    public TreeListControl()
    {
        Focusable = true;
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) =>
        {
            _textCache.Clear();
            InvalidateVisual();
        };
    }

    public List<TreeListColumn> Columns { get; } = [];

    public double RowHeight { get; set; } = DefaultRowHeight;

    public bool ShowHeader { get; set; } = true;

    /// <summary>Groups (folders) before the other nodes in any sort order ("Folders at top").</summary>
    public bool GroupsFirst { get; set; } = true;

    /// <summary>Allows dragging nodes (the <see cref="DropRequested"/> handler decides).</summary>
    public bool AllowDrag { get; set; }

    /// <summary>Allows in-place rename with F2.</summary>
    public bool AllowRename { get; set; }

    /// <summary>Sort column (-1 = insertion order).</summary>
    public int SortColumn => _sortColumn;

    public bool SortDescending => _sortDescending;

    public IReadOnlyList<TreeListNode> Roots => _roots;

    /// <summary>Visible (flattened) nodes, in drawing order.</summary>
    public IReadOnlyList<TreeListNode> VisibleNodes => _visible;

    /// <summary>Bars on numeric columns (Preferences › General › Display bars).</summary>
    public bool ShowBars
    {
        get => _showBars;
        set
        {
            _showBars = value;
            InvalidateVisual();
        }
    }

    private bool _showBars = true;

    public TreeListNode? FocusedNode
    {
        get => _focused;
        set
        {
            if (ReferenceEquals(_focused, value))
            {
                return;
            }
            SetFocus(value, select: true);
        }
    }

    /// <summary>Multi-selection with Ctrl and Shift (Database tab object list, Host tab processes).</summary>
    public bool MultiSelect { get; set; }

    /// <summary>Selected nodes in drawing order; without multi-selection, the focused node.</summary>
    public IReadOnlyList<TreeListNode> SelectedNodes => MultiSelect
        ? _visible.Where(_selected.Contains).ToList()
        : _focused is null ? [] : [_focused];

    public event EventHandler? SelectionChanged;

    public bool CanCopy => SelectedNodes.Count > 0;

    public bool CanCut => false;

    public bool CanPaste => false;

    public bool CanSelectAll => MultiSelect && _visible.Count > 0;

    public bool CanUndo => false;

    /// <summary>Copy: the visible columns of the selected rows, separated by tabs, one line per node.</summary>
    public async Task CopyAsync()
    {
        var visible = Columns.Select((c, i) => (c, i)).Where(x => x.c.Visible).Select(x => x.i).ToList();
        var text = string.Join(Environment.NewLine, SelectedNodes.Select(n => string.Join("\t", visible.Select(i => n[i]))));
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
        }
    }

    public Task CutAsync() => Task.CompletedTask;

    public Task PasteAsync() => Task.CompletedTask;

    public void Undo()
    {
    }

    /// <summary>Selects every visible node (Ctrl+A).</summary>
    public void SelectAll()
    {
        if (!MultiSelect)
        {
            return;
        }
        _selected.Clear();
        _selected.UnionWith(_visible);
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public int TopRow
    {
        get => _topRow;
        set
        {
            var clamped = Math.Clamp(value, 0, MaxTopRow);
            if (clamped != _topRow)
            {
                _topRow = clamped;
                InvalidateVisual();
                ScrollChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public double ScrollX
    {
        get => _scrollX;
        set
        {
            var clamped = Math.Clamp(value, 0, MaxScrollX);
            if (Math.Abs(clamped - _scrollX) > 0.1)
            {
                _scrollX = clamped;
                InvalidateVisual();
                ScrollChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public int ViewportRows => Math.Max(1, (int)((Bounds.Height - (ShowHeader ? HeaderHeight : 0)) / RowHeight));

    public int MaxTopRow => Math.Max(0, _visible.Count - ViewportRows);

    public double TotalWidth => Columns.Where(c => c.Visible).Sum(c => c.Width);

    public double MaxScrollX => Math.Max(0, TotalWidth - Bounds.Width);

    public event EventHandler? FocusedNodeChanged;

    /// <summary>Double click or Enter on a node.</summary>
    public event EventHandler<TreeListNode>? NodeActivated;

    public event EventHandler<TreeListDropEventArgs>? DropRequested;

    public event EventHandler<TreeListRenameEventArgs>? RenameRequested;

    /// <summary>Right click on the header (columns menu).</summary>
    public event EventHandler<Point>? HeaderContextRequested;

    public event EventHandler? ScrollChanged;

    public event EventHandler? SortChanged;

    /// <summary>Replaces the nodes (keeps the focus if the same <see cref="TreeListNode.Tag"/> is still there).</summary>
    public void SetRoots(IEnumerable<TreeListNode> roots)
    {
        var selectedTags = _selected.Select(n => n.Tag).Where(t => t is not null).ToHashSet();
        var focusedTag = _focused?.Tag;
        _roots = [.. roots];
        ApplySort();
        Rebuild();
        if (focusedTag is not null)
        {
            _focused = AllNodes().FirstOrDefault(n => Equals(n.Tag, focusedTag));
        }
        else if (_focused is not null && !AllNodes().Contains(_focused))
        {
            _focused = null;
        }
        _selected.Clear();
        if (selectedTags.Count > 0)
        {
            _selected.UnionWith(AllNodes().Where(n => n.Tag is not null && selectedTags.Contains(n.Tag)));
        }
        else if (_focused is not null)
        {
            _selected.Add(_focused);
        }
        InvalidateVisual();
    }

    /// <summary>Row filter: matching nodes and their ancestors stay visible.</summary>
    public void SetFilter(Func<TreeListNode, bool>? filter)
    {
        _filter = filter;
        Rebuild();
        InvalidateVisual();
    }

    public void SortBy(int column, bool descending)
    {
        _sortColumn = column;
        _sortDescending = descending;
        ApplySort();
        Rebuild();
        InvalidateVisual();
        SortChanged?.Invoke(this, EventArgs.Empty);
    }

    public IEnumerable<TreeListNode> AllNodes() => _roots.SelectMany(r => new[] { r }.Concat(r.Descendants()));

    public void Expand(TreeListNode node, bool expanded = true)
    {
        if (node.Children.Count == 0 || node.IsExpanded == expanded)
        {
            return;
        }
        node.IsExpanded = expanded;
        Rebuild();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? TotalWidth : availableSize.Width, double.IsInfinity(availableSize.Height) ? 200 : availableSize.Height);

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_editor is not null && _editing is not null)
        {
            var row = _visible.IndexOf(_editing) - _topRow;
            var x = NameColumnTextLeft(_editing) - _scrollX;
            var width = Math.Max(80, FirstVisibleColumnWidth() - (x + _scrollX));
            _editor.Arrange(new Rect(x, RowTop(row) - 1, width, RowHeight + 2));
        }
        TopRow = _topRow;
        return finalSize;
    }
}

/// <summary><see cref="TreeListControl"/> with vertical and horizontal scrollbars.</summary>
public sealed class TreeListView : DockPanel
{
    private readonly ScrollBar _vertical = new() { Orientation = Orientation.Vertical, AllowAutoHide = false, SmallChange = 1 };
    private readonly ScrollBar _horizontal = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false, SmallChange = 20 };
    private bool _syncing;

    public TreeListView()
    {
        SetDock(_horizontal, Dock.Bottom);
        SetDock(_vertical, Dock.Right);
        Children.Add(_horizontal);
        Children.Add(_vertical);
        Children.Add(List);
        List.ScrollChanged += (_, _) => Sync();
        List.SizeChanged += (_, _) => Sync();
        _vertical.ValueChanged += (_, e) =>
        {
            if (!_syncing)
            {
                List.TopRow = (int)Math.Round(e.NewValue);
            }
        };
        _horizontal.ValueChanged += (_, e) =>
        {
            if (!_syncing)
            {
                List.ScrollX = e.NewValue;
            }
        };
    }

    public TreeListControl List { get; } = new();

    private void Sync()
    {
        _syncing = true;
        try
        {
            _vertical.Maximum = List.MaxTopRow;
            _vertical.ViewportSize = List.ViewportRows;
            _vertical.LargeChange = Math.Max(1, List.ViewportRows - 1);
            _vertical.Value = List.TopRow;
            _vertical.IsVisible = List.MaxTopRow > 0;
            _horizontal.Maximum = List.MaxScrollX;
            _horizontal.ViewportSize = List.Bounds.Width;
            _horizontal.Value = List.ScrollX;
            _horizontal.IsVisible = List.MaxScrollX > 0;
        }
        finally
        {
            _syncing = false;
        }
    }
}
