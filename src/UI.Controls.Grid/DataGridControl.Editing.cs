using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Eunomia.Engine.Results;

namespace Eunomia.UI.Controls.Grid;

public sealed partial class DataGridControl
{
    /// <summary>Saves the pending row (Ctrl+Enter, moving to another row, click on empty space).</summary>
    public async Task<bool> CommitPendingAsync()
    {
        if (!Edits.HasPending)
        {
            return true;
        }
        if (CommitHandler is not { } handler)
        {
            Edits.Commit();
            return true;
        }
        if (IsCommitting)
        {
            return false;
        }
        var commit = new GridRowCommit(Edits.PendingRow, Edits.PendingIsInsert, new Dictionary<int, CellValue>(Edits.PendingValues));
        var sourceBefore = _lastRowCount;
        IsCommitting = true;
        GridCommitResult result;
        try
        {
            result = await handler(commit).ConfigureAwait(true);
        }
        finally
        {
            IsCommitting = false;
        }
        var ok = result.Ok;
        // A new row moved if more source rows arrived during the save.
        var row = commit.IsInsert ? commit.Row + (_lastRowCount - sourceBefore) : commit.Row;
        if (ok && Edits.PendingRow == row)
        {
            // Only what was sent is saved: a value typed while the save ran stays pending.
            Edits.Commit(commit.Values);
            foreach (var (column, value) in result.Row ?? new Dictionary<int, CellValue>())
            {
                Edits.SetCommitted(row, column, value);
            }
        }
        else if (!ok && Edits.PendingRow == row && Selection.FocusedRow != row)
        {
            // The row stays changed and the focus goes back to it (like HeidiSQL).
            FocusCell(row, Math.Max(0, Selection.FocusedColumn));
        }
        InvalidateVisual();
        return ok;
    }

    /// <summary>Post (Ctrl+Enter): closes the editor keeping the value and saves the row.</summary>
    public Task<bool> PostAsync()
    {
        EndEdit(commit: true);
        return CommitPendingAsync();
    }

    /// <summary>Cancel editing (Esc): closes the editor without keeping the value; with no editor open, discards the row's changes.</summary>
    public void CancelEditing()
    {
        if (IsEditing)
        {
            EndEdit(commit: false);
        }
        else
        {
            Execute(GridCommand.DiscardRow);
        }
    }

    /// <summary>
    /// New row at the end with <paramref name="values"/> (Insert row, Duplicate row), after saving the pending one; returns
    /// the index or -1.
    /// </summary>
    public async Task<long> InsertRowAsync(IReadOnlyDictionary<int, CellValue>? values = null)
    {
        if (_source is null)
        {
            return -1;
        }
        if (IsReadOnly)
        {
            EditRefused?.Invoke(this, EventArgs.Empty);
            return -1;
        }
        EndEdit(commit: true);
        if (!await CommitPendingAsync().ConfigureAwait(true))
        {
            return -1;
        }
        var row = Edits.InsertRow(SourceRows);
        foreach (var (column, value) in values ?? new Dictionary<int, CellValue>())
        {
            Edits.SetValue(row, column, value);
        }
        Selection.Focus(row, Math.Max(0, Selection.FocusedColumn));
        EnsureVisible(row, Selection.FocusedColumn);
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
        return row;
    }

    /// <summary>Puts a value in a cell (Insert value ▸, Ctrl+V, Ctrl+X), saving the pending row of another row first.</summary>
    public async Task<bool> SetCellValueAsync(long row, int column, CellValue value)
    {
        if (IsCommitting || _source is null || row < 0 || row >= RowCount || column < 0 || column >= Columns.Count)
        {
            return false;
        }
        if (IsReadOnly)
        {
            EditRefused?.Invoke(this, EventArgs.Empty);
            return false;
        }
        EndEdit(commit: true);
        if (Edits.HasPending && Edits.PendingRow != row && !await CommitPendingAsync().ConfigureAwait(true))
        {
            return false;
        }
        Edits.SetValue(row, column, value);
        InvalidateVisual();
        return true;
    }

    public Task BeginEditAsync() => BeginEditAsync(null);

    /// <summary>Opens the editor of the focused cell; <paramref name="editor"/> forces one (SQL function, no FK lookup).</summary>
    public async Task BeginEditAsync(GridCellEditor? editor)
    {
        if (_source is null || IsEditing || IsCommitting || Selection.FocusedRow < 0)
        {
            return;
        }
        if (IsReadOnly)
        {
            EditRefused?.Invoke(this, EventArgs.Empty);
            return;
        }
        var source = _source;
        var row = Selection.FocusedRow;
        var column = Selection.FocusedColumn;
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
        if (!StillEditable(source, row, column))
        {
            return;
        }
        var spec = editor ?? (EditorProvider is { } provider ? await provider(row, column, value).ConfigureAwait(true) : null) ?? new TextCellEditor();
        if (!StillEditable(source, row, column))
        {
            return;
        }
        if (spec is PopupCellEditor || (spec is TextCellEditor && value is { } long1 && (long1.Length >= 256 || long1.AsSpan().IndexOfAny('\r', '\n') >= 0)))
        {
            PopupEditRequested?.Invoke(this, new GridPopupEditEventArgs(row, column, value, spec is PopupCellEditor { IsBinary: true }));
            return;
        }
        if (spec is TextCellEditor text)
        {
            text.OnPopup = current =>
            {
                EndEdit(commit: false);
                PopupEditRequested?.Invoke(this, new GridPopupEditEventArgs(row, column, current, IsBinary: false));
            };
        }
        EnsureVisible(row, column);
        _editRow = row;
        _editColumn = column;
        _editOriginalNull = value is null;
        _editOriginalText = value ?? string.Empty;
        _editorSpec = spec;
        _editor = spec.Create(value, _fontSize, new FontFamily(FontFamilyName));
        _editor.LostFocus += (_, _) =>
        {
            // An open list has the focus in its popup; the editor only closes when the focus really leaves.
            if (_editor is not null && !_editor.IsKeyboardFocusWithin && _editor is not ComboBox { IsDropDownOpen: true })
            {
                EndEdit(commit: true);
            }
        };
        VisualChildren.Add(_editor);
        LogicalChildren.Add(_editor);
        InvalidateArrange();
        _editor.Focus();
    }

    /// <summary>
    /// After an await in <see cref="BeginEditAsync(GridCellEditor?)"/>: same source, same focused cell, no editor and no
    /// save started meanwhile (Ctrl+Enter while the value loads).
    /// </summary>
    private bool StillEditable(IRowSource source, long row, int column) =>
        ReferenceEquals(source, _source) && row == Selection.FocusedRow && column == Selection.FocusedColumn && !IsEditing && !IsCommitting;

    /// <summary>Closes the in-place editor; with <paramref name="commit"/>, keeps the value in the edit buffer.</summary>
    public void EndEdit(bool commit)
    {
        if (_editor is null)
        {
            return;
        }
        var editor = _editor;
        var spec = _editorSpec;
        // Only takes the focus back when the editor had it (Enter, Esc, Tab): when the focus left for another
        // control (the SQL editor, a filter box), it stays there.
        var refocus = editor.IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null;
        _editor = null;
        _editorSpec = null;
        if (commit && spec?.Read(editor, _editOriginalNull ? null : _editOriginalText) is { } value
            && (!Edits.HasPending || Edits.PendingRow == _editRow))
        {
            Edits.SetValue(_editRow, _editColumn, value);
        }
        VisualChildren.Remove(editor);
        LogicalChildren.Remove(editor);
        _editRow = -1;
        _editColumn = -1;
        if (refocus)
        {
            Focus();
        }
        InvalidateVisual();
    }
}
