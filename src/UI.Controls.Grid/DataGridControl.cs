using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Eunomia.Engine.Results;
using Eunomia.UI.Controls.Common.Input;

namespace Eunomia.UI.Controls.Grid;

/// <summary>
/// Eunomia's own data grid (section 15): drawn cell by cell on a single visual element, with row and column
/// virtualisation, no per-row objects. Row selection + a focused cell, in-place editing with a
/// <see cref="TextBox"/> over the cell (IME and the text control's accessibility), the section 4.4 keymap, a fixed
/// <c>#</c> column, a "no. name" header with a key icon, colours by type, <c>(NULL)</c>, PK in bold, numbers aligned
/// right, Ctrl+C of the focused cell (D10).
/// </summary>
public sealed partial class DataGridControl : Control, IEditTarget
{
    public const double CellPadding = 4;
    /// <summary>Column index the <c>#</c> column uses in the text cache (outside the data columns).</summary>
    public const int RowNumberColumn = -1;

    /// <summary>Block columns already in memory that a frame may format on the spot (the rest comes from the background prefetch).</summary>
    private const int SyncFormatBudget = 24;

    private static readonly TimeSpan SearchReset = TimeSpan.FromSeconds(1);
    private static bool _clipboardIsNull;

    private readonly CellTextCache _textCache = new(12_000);
    private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor AutoScrollCursor = new(StandardCursorType.SizeAll);
    private readonly GridAutoScroll _autoScroll = new();
    private TimeSpan _lastAutoScrollFrame;
    private readonly Dictionary<int, HeaderLayouts> _headerCache = [];
    private long _lastRowCount;
    private readonly Dictionary<string, Avalonia.Media.TextFormatting.TextLayout> _sortGlyphCache = new(StringComparer.Ordinal);
    private ImmutableSolidColorBrush? _sessionBrush;
    private ImmutableSolidColorBrush? _sessionTint;
    private ImmutablePen? _keyPen;
    private StreamGeometry? _modifiedMarker;
    private uint _sessionColor;
    private IRowSource? _source;
    private FormattedCellCache? _cells;
    private GridPalette _palette = GridPalette.Light;
    private Typeface _typeface;
    private GlyphRunFactory? _glyphs;
    private GlyphRunFactory? _boldGlyphs;
    private Typeface _boldTypeface;
    private double _fontSize = 8 * 96.0 / 72.0;
    private long _topRow;
    private double _scrollX;
    private long _prefetchFrom = -1;
    private long _prefetchTo = -1;
    private int _prefetchFirstColumn = -1;
    private int _prefetchLastColumn = -1;
    private bool _invalidatePosted;
    private Control? _editor;
    private GridCellEditor? _editorSpec;
    private long _editRow = -1;
    private int _editColumn = -1;
    private bool _editOriginalNull;
    private string _editOriginalText = string.Empty;
    private string _search = string.Empty;
    private DateTime _lastSearch;
    private int _resizeColumn = -1;
    private double _resizeStartX;
    private double _resizeStartWidth;
    private int _syncFormatBudget;

    public DataGridControl()
    {
        Focusable = true;
        ClipToBounds = true;
        _typeface = new Typeface(_fontFamilyName);
        _boldTypeface = new Typeface(_fontFamilyName, FontStyle.Normal, FontWeight.Bold);
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        Selection.Changed += (_, _) =>
        {
            InvalidateVisual();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        };
        Edits.RowCommitted += (_, _) => InvalidateVisual();
        HookSelectionAggregates();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    public GridSelection Selection { get; } = new();

    public GridEditBuffer Edits { get; } = new();

    public GridColumns Columns { get; } = new();

    public GridKeymap Keymap { get; } = new();

    public CultureInfo Culture { get; set; } = CultureInfo.CurrentCulture;

    /// <summary>Grid font name (<c>font.grid</c>: Tahoma 8 pt; Preferences › Grid formatting).</summary>
    public string FontFamilyName
    {
        get => _fontFamilyName;
        set
        {
            _fontFamilyName = string.IsNullOrWhiteSpace(value) ? "Tahoma" : value;
            _typeface = new Typeface(_fontFamilyName);
            _boldTypeface = new Typeface(_fontFamilyName, FontStyle.Normal, FontWeight.Bold);
            _glyphs = null;
            _boldGlyphs = null;
            _textCache.Clear();
            ClearHeaderCache();
            InvalidateVisual();
        }
    }

    private string _fontFamilyName = "Tahoma";

    /// <summary>Maximum column width for automatic sizing (Preferences › Grid formatting › Maximum column width).</summary>
    public double MaxAutoColumnWidth { get; set; } = GridColumns.MaxAutoWidth;

    /// <summary>Font size in DIPs (8 pt = 10.67 px). Ctrl+wheel zooms.</summary>
    public double FontSize
    {
        get => _fontSize;
        set
        {
            _fontSize = Math.Clamp(value, 6, 40);
            _glyphs = null;
            _boldGlyphs = null;
            _textCache.Clear();
            ClearHeaderCache();
            InvalidateVisual();
            ScrollChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Fixed row height: text height + 7 px, like HeidiSQL (18 px with Tahoma 8 pt).</summary>
    public double RowHeight => Math.Ceiling(_fontSize) + 7;

    public double HeaderHeight => RowHeight;

    /// <summary>Session colour in ARGB, background of the <c>#</c> column. 0 = theme colour.</summary>
    public uint SessionColor
    {
        get => _sessionColor;
        set
        {
            _sessionColor = value;
            _sessionBrush = value == 0 ? null : new ImmutableSolidColorBrush(value | 0xFF000000);
            _sessionTint = null;
            InvalidateVisual();
        }
    }

    public IRowSource? Source => _source;

    public FormattedCellCache? Cells => _cells;

    public long SourceRows => _source?.RowCount.Count ?? 0;

    /// <summary>Source rows plus new rows.</summary>
    public long RowCount => SourceRows + Edits.InsertedRows;

    public long TopRow
    {
        get => _topRow;
        set
        {
            var clamped = Math.Clamp(value, 0, MaxTopRow);
            if (clamped == _topRow)
            {
                return;
            }
            _topRow = clamped;
            InvalidateVisual();
            if (IsEditing)
            {
                // The open editor moves with its cell.
                InvalidateArrange();
            }
            ScrollChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public double ScrollX
    {
        get => _scrollX;
        set
        {
            var clamped = Math.Clamp(value, 0, MaxScrollX);
            if (clamped == _scrollX)
            {
                return;
            }
            _scrollX = clamped;
            InvalidateVisual();
            if (IsEditing)
            {
                // The open editor moves with its cell.
                InvalidateArrange();
            }
            ScrollChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public double RowNumberWidth { get; private set; } = 40;

    public int ViewportRows => Math.Max(1, (int)((Bounds.Height - HeaderHeight) / RowHeight));

    public double DataViewportWidth => Math.Max(0, Bounds.Width - RowNumberWidth);

    public long MaxTopRow => Math.Max(0, RowCount - ViewportRows);

    public double MaxScrollX => Math.Max(0, Columns.TotalWidth - DataViewportWidth);

    public bool IsEditing => _editor is not null;

    /// <summary>Text of the open in-place editor (for tests).</summary>
    public TextBox? Editor => _editor as TextBox;

    /// <summary>Control of the open editor (text, list, SET, date/time).</summary>
    public Control? EditorControl => _editor;

    /// <summary>
    /// Per-cell editor (FAM-G07): receives the row, the column and the current value; <c>null</c> = plain text. Text with 256
    /// characters or more, or with line breaks, opens the window editor (<see cref="PopupEditRequested"/>).
    /// </summary>
    public Func<long, int, string?, Task<GridCellEditor?>>? EditorProvider { get; set; }

    /// <summary>Request for the window editor (long text, "…", binary): the grid's user shows it and sets the value.</summary>
    public event EventHandler<GridPopupEditEventArgs>? PopupEditRequested;

    /// <summary>UI thread time spent in the last <see cref="Render"/> (for benchmarks).</summary>
    public TimeSpan LastRenderTime { get; private set; }

    /// <summary><see cref="Stopwatch.GetTimestamp"/> at the end of the last <see cref="Render"/> (for benchmarks).</summary>
    public long LastRenderEndTimestamp { get; private set; }

    /// <summary>Cell texts prepared since the start (for benchmarks).</summary>
    public long TextLayoutsCreated => _textCache.Created;

    /// <summary>Of those, how many needed full shaping (<c>TextLayout</c>).</summary>
    public long TextLayoutsShaped => _textCache.CreatedWithShaping;

    /// <summary>Free scroll with the middle button (for tests).</summary>
    public GridAutoScroll AutoScroll => _autoScroll;

    public event EventHandler? ScrollChanged;

    public event EventHandler? StatusChanged;

    /// <summary>PgDn on the last row: a request for "Next" (more rows), as in HeidiSQL's Data tab.</summary>
    public event EventHandler? NextPageRequested;

    /// <summary>Automatic sizing in progress (the one from <see cref="SetSource"/> or from the arrival of the first rows).</summary>
    public Task PendingAutoSize { get; private set; } = Task.CompletedTask;

    /// <summary>Ctrl+End (last row): in the Data tab, a request for "Show all".</summary>
    public event EventHandler? LastRowRequested;

    /// <summary>No editing and no new rows (a result without a sufficient key, or without a source table).</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>
    /// Saves the pending row to the server (FAM-G08): returns whether it saved. Without a handler, the save stays in the edit
    /// buffer only. A failure keeps the row changed (triangles) and the focus goes back to it.
    /// </summary>
    public Func<GridRowCommit, Task<GridCommitResult>>? CommitHandler { get; set; }

    /// <summary>A save is running (editing waits for it).</summary>
    public bool IsCommitting { get; private set; }

    /// <summary>Attempt to edit a read-only grid (the grid's user explains why).</summary>
    public event EventHandler? EditRefused;

    /// <summary>Binds the grid to a source. Display formatting uses <see cref="Culture"/>.</summary>
    public void SetSource(IRowSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_source is not null)
        {
            _source.BlocksAvailable -= OnDataArrived;
        }
        if (_cells is not null)
        {
            _cells.Formatted -= OnDataArrived;
        }
        _source = source;
        _cells = new FormattedCellCache(source, new DisplayFormatter(Culture));
        _source.BlocksAvailable += OnDataArrived;
        _cells.Formatted += OnDataArrived;
        _textCache.Clear();
        ClearHeaderCache();
        _topRow = 0;
        _scrollX = 0;
        _prefetchFrom = _prefetchTo = -1;
        _lastRowCount = source.RowCount.Count;
        Edits.Reset();
        Selection.Clear();
        UpdateRowNumberWidth();
        Columns.SetWidths(DefaultWidths(source.Schema));
        if (source.RowCount.Count > 0)
        {
            Selection.Focus(0, 0);
        }
        PendingAutoSize = AutoSizeColumnsAsync(0);
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Cell rectangle in control coordinates (may be outside the viewport).</summary>
    public Rect CellBounds(long row, int column)
    {
        var x = RowNumberWidth + Columns.OffsetOf(column) - _scrollX;
        var y = HeaderHeight + ((row - _topRow) * RowHeight);
        return new Rect(x, y, Columns.WidthOf(column), RowHeight);
    }

    /// <summary>
    /// Value of a source cell for editing and copying, lossless (<see cref="DisplayFormatter.FormatRaw"/>): never the
    /// display text (culture separators, cut binary), which saved back would change the value. With an
    /// <see cref="IFullValueSource"/>, cells cut in the SELECT come complete from the server.
    /// </summary>
    public async ValueTask<string?> GetRawTextAsync(long row, int column)
    {
        if (_source is null || row >= SourceRows)
        {
            return null;
        }
        if (_source is IFullValueSource full)
        {
            return await full.GetFullTextAsync(row, column).ConfigureAwait(true);
        }
        var block = await _source.GetBlockAsync((int)(row / _source.BlockSize)).ConfigureAwait(true);
        return DisplayFormatter.FormatRaw(block, (int)(row - block.FirstRow), column);
    }

    /// <summary>Display text of a cell, if it is available without I/O (for tests and accessibility).</summary>
    public string? GetDisplayText(long row, int column)
    {
        if (Edits.TryGetValue(row, column, out var edited))
        {
            return edited.Text ?? DisplayFormatter.NullText;
        }
        if (row >= SourceRows)
        {
            return _source!.Schema[column].IsNullable ? DisplayFormatter.NullText : string.Empty;
        }
        if (_cells is null)
        {
            return null;
        }
        var block = (int)(row / _source!.BlockSize);
        return _cells.TryGet(block, column, formatIfResident: true, out var texts)
            ? texts[(int)(row - ((long)block * _source.BlockSize))]
            : null;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_editor is not null)
        {
            var cell = CellBounds(_editRow, _editColumn);
            var rows = _editorSpec?.Rows ?? 1;
            _editor.Arrange(new Rect(cell.X, cell.Y - 1, Math.Max(cell.Width + 1, 40), (cell.Height * rows) + 2));
        }
        return finalSize;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _editor?.Measure(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _topRow = Math.Clamp(_topRow, 0, MaxTopRow);
        _scrollX = Math.Clamp(_scrollX, 0, MaxScrollX);
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyTheme();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DataGridAutomationPeer(this);

    private void UpdateRowNumberWidth()
    {
        var estimator = new TextWidthEstimator(_typeface, _fontSize);
        var widest = Math.Max(1, RowCount + 1000).ToString("N0", Culture);
        RowNumberWidth = Math.Ceiling(estimator.Measure(widest) + (2 * CellPadding) + 4);
    }

    private void ApplyTheme()
    {
        _palette = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? GridPalette.Dark : GridPalette.Light;
        _sessionTint = null;
        _keyPen = null;
        _textCache.Clear();
        ClearHeaderCache();
        InvalidateVisual();
    }
}

/// <summary>Click on a grid header: column (-1 outside the columns) and modifiers.</summary>
public sealed class GridHeaderEventArgs(int column, KeyModifiers modifiers) : EventArgs
{
    public int Column { get; } = column;

    public KeyModifiers Modifiers { get; } = modifiers;
}

/// <summary>Sorting of a column in the header: direction and position (1 = first) in the ORDER BY.</summary>
public readonly record struct GridSortIndicator(bool Descending, int Position);
