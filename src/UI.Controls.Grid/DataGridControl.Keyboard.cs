using System.Globalization;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Eunomia.Engine.Results;
using Eunomia.UI.Controls.Common.Input;

namespace Eunomia.UI.Controls.Grid;

public sealed partial class DataGridControl
{
    /// <summary>Runs a keymap command (also used by tests and benchmarks).</summary>
    public bool Execute(GridCommand command)
    {
        if (_source is null)
        {
            return false;
        }
        var row = Math.Max(0, Selection.FocusedRow);
        var column = Selection.FocusedColumn;
        var last = RowCount - 1;
        switch (command)
        {
            case GridCommand.MoveUp:
                EndEdit(commit: true);
                MoveTo(row - 1, column, SelectMode.Replace);
                return true;
            case GridCommand.MoveDown:
                EndEdit(commit: true);
                if (row >= last)
                {
                    if (!IsReadOnly)
                    {
                        _ = InsertRowAsync();
                    }
                }
                else
                {
                    MoveTo(row + 1, column, SelectMode.Replace);
                }
                return true;
            case GridCommand.MoveLeft:
                Selection.FocusColumn(Math.Max(0, column - 1));
                EnsureVisible(row, Selection.FocusedColumn);
                return true;
            case GridCommand.MoveRight:
                Selection.FocusColumn(Math.Min(Columns.Count - 1, column + 1));
                EnsureVisible(row, Selection.FocusedColumn);
                return true;
            case GridCommand.PageDown:
                if (row >= last)
                {
                    NextPageRequested?.Invoke(this, EventArgs.Empty);
                    return true;
                }
                MoveTo(row + ViewportRows - 1, column, SelectMode.Replace);
                return true;
            case GridCommand.PageUp:
                MoveTo(row - ViewportRows + 1, column, SelectMode.Replace);
                return true;
            case GridCommand.FirstColumn:
                Selection.FocusColumn(0);
                EnsureVisible(row, 0);
                return true;
            case GridCommand.LastColumn:
                Selection.FocusColumn(Columns.Count - 1);
                EnsureVisible(row, Columns.Count - 1);
                return true;
            case GridCommand.FirstRow:
                MoveTo(0, column, SelectMode.Replace);
                return true;
            case GridCommand.LastRow:
                // In the Data tab, Ctrl+End is also "Show all" (appendix D B3): the grid's user loads the rest.
                LastRowRequested?.Invoke(this, EventArgs.Empty);
                MoveTo(last, column, SelectMode.Replace);
                return true;
            case GridCommand.ExtendUp:
                MoveTo(row - 1, column, SelectMode.Extend);
                return true;
            case GridCommand.ExtendDown:
                MoveTo(row + 1, column, SelectMode.Extend);
                return true;
            case GridCommand.ExtendPageUp:
                MoveTo(row - ViewportRows + 1, column, SelectMode.Extend);
                return true;
            case GridCommand.ExtendPageDown:
                MoveTo(row + ViewportRows - 1, column, SelectMode.Extend);
                return true;
            case GridCommand.ExtendFirstRow:
                MoveTo(0, column, SelectMode.Extend);
                return true;
            case GridCommand.ExtendLastRow:
                MoveTo(last, column, SelectMode.Extend);
                return true;
            case GridCommand.FocusUp:
                MoveTo(row - 1, column, SelectMode.FocusOnly);
                return true;
            case GridCommand.FocusDown:
                MoveTo(row + 1, column, SelectMode.FocusOnly);
                return true;
            case GridCommand.BeginEdit:
                _ = BeginEditAsync();
                return true;
            case GridCommand.EndEdit:
                EndEdit(commit: true);
                return true;
            case GridCommand.CancelEdit:
                EndEdit(commit: false);
                return true;
            case GridCommand.NextCell:
            case GridCommand.PreviousCell:
                EndEdit(commit: true);
                var next = column + (command == GridCommand.NextCell ? 1 : -1);
                if (next >= 0 && next < Columns.Count)
                {
                    Selection.FocusColumn(next);
                    EnsureVisible(row, next);
                    _ = BeginEditAsync();
                }
                return true;
            case GridCommand.CommitRow:
                EndEdit(commit: true);
                _ = CommitPendingAsync();
                return true;
            case GridCommand.DiscardRow:
                // During a save the pending row is on its way to the server: discarding it now would lose the result.
                if (Edits.HasPending && !IsCommitting)
                {
                    var wasInsert = Edits.PendingIsInsert;
                    Edits.Discard();
                    if (wasInsert)
                    {
                        MoveTo(Math.Min(row, RowCount - 1), column, SelectMode.Replace);
                    }
                    InvalidateVisual();
                }
                return true;
            case GridCommand.SelectAll:
                Selection.SelectAll(RowCount);
                return true;
            case GridCommand.InvertSelection:
                Selection.Invert(RowCount);
                return true;
            case GridCommand.Copy:
                _ = CopyFocusedCellAsync();
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Text Ctrl+C puts on the clipboard (section 4.6): the full value of the focused cell, integers without a
    /// separator, NULL as empty text, without NUL characters. Also returns whether the value was NULL.
    /// </summary>
    public async Task<(string Text, bool IsNull)> GetCopyTextAsync()
    {
        var row = Selection.FocusedRow;
        var column = Selection.FocusedColumn;
        if (_source is null || row < 0)
        {
            return (string.Empty, false);
        }
        string? value;
        if (Edits.TryGetValue(row, column, out var edited))
        {
            value = edited.Text;
        }
        else if (row >= SourceRows)
        {
            value = null;
        }
        else
        {
            value = await GetRawTextAsync(row, column).ConfigureAwait(true);
        }
        return value is null ? (string.Empty, true) : (value.Replace("\0", string.Empty, StringComparison.Ordinal), false);
    }

    /// <summary>The last copy was a NULL (HeidiSQL uses this to paste NULL).</summary>
    public static bool ClipboardIsNull => _clipboardIsNull;

    public async Task CopyFocusedCellAsync()
    {
        var (text, isNull) = await GetCopyTextAsync().ConfigureAwait(true);
        _clipboardIsNull = isNull;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_autoScroll.IsActive)
        {
            // Any key ends the free scroll (Esc included), as on Windows.
            StopAutoScroll(null);
            e.Handled = true;
            return;
        }
        if (e.Handled || IsEditing)
        {
            return;
        }
        var command = Keymap.Resolve(e.Key, e.KeyModifiers, GridKeyContext.Navigation);
        if (command != GridCommand.None && Execute(command))
        {
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || IsEditing || string.IsNullOrEmpty(e.Text) || _source is null)
        {
            return;
        }
        // Incremental search on the focused column, in the blocks already in memory.
        var now = DateTime.UtcNow;
        _search = now - _lastSearch > SearchReset ? e.Text : _search + e.Text;
        _lastSearch = now;
        var column = Selection.FocusedColumn;
        var start = Math.Max(0, Selection.FocusedRow);
        var limit = Math.Min(SourceRows, start + (8L * _source.BlockSize));
        for (var row = start; row < limit; row++)
        {
            var text = GetDisplayText(row, column);
            if (text is not null && Culture.CompareInfo.IsPrefix(text, _search, CompareOptions.IgnoreCase))
            {
                MoveTo(row, column, SelectMode.Replace);
                break;
            }
        }
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsEditing)
        {
            return;
        }
        var command = Keymap.Resolve(e.Key, e.KeyModifiers, GridKeyContext.Editing);
        // An open list handles its own keys; editors with arrows use ↑/↓.
        if (_editor is ComboBox { IsDropDownOpen: true }
            || (_editorSpec?.UsesArrows == true && command is GridCommand.MoveUp or GridCommand.MoveDown))
        {
            return;
        }
        if (command != GridCommand.None && Execute(command))
        {
            e.Handled = true;
        }
    }

    private void MoveTo(long row, int column, SelectMode mode)
    {
        if (RowCount == 0)
        {
            return;
        }
        row = Math.Clamp(row, 0, RowCount - 1);
        CommitIfOtherRow(row);
        Selection.Focus(row, Math.Clamp(column, 0, Columns.Count - 1), mode);
        EnsureVisible(row, Selection.FocusedColumn);
    }

    /// <summary>Save when moving to another row (FAM-G08); if it fails, the focus goes back to the changed row.</summary>
    private void CommitIfOtherRow(long row)
    {
        if (Edits.HasPending && Edits.PendingRow != row)
        {
            _ = CommitPendingAsync();
        }
    }

    /// <summary>Focuses a cell and shows it (Find in the grid).</summary>
    public void FocusCell(long row, int column)
    {
        Selection.Focus(row, column);
        EnsureVisible(row, column);
        InvalidateVisual();
    }

    private void EnsureVisible(long row, int column)
    {
        if (row < _topRow)
        {
            TopRow = row;
        }
        else if (row >= _topRow + ViewportRows)
        {
            TopRow = row - ViewportRows + 1;
        }
        if (column >= 0 && column < Columns.Count)
        {
            var left = Columns.OffsetOf(column);
            var right = left + Columns.WidthOf(column);
            if (left < _scrollX)
            {
                ScrollX = left;
            }
            else if (right > _scrollX + DataViewportWidth)
            {
                ScrollX = right - DataViewportWidth;
            }
        }
        InvalidateArrange();
    }
}
