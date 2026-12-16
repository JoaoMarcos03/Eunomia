using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using Eunomia.UI.Controls.Common.Input;
using Eunomia.UI.Controls.Common.Theming;

namespace Eunomia.UI.Controls.Common.TreeList;

public sealed partial class TreeListControl
{
    public void BeginRename(TreeListNode? node = null)
    {
        node ??= _focused;
        if (!AllowRename || node is null)
        {
            return;
        }
        EnsureVisible(node);
        var row = _visible.IndexOf(node) - _topRow;
        var x = NameColumnTextLeft(node) - _scrollX;
        var width = Math.Max(80, FirstVisibleColumnWidth() - (x + _scrollX));
        _editing = node;
        _editor = new TextBox
        {
            Text = node[0],
            MinHeight = 0,
            Height = RowHeight + 2,
            Padding = new Thickness(2, 0),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _editor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitRename();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelRename();
            }
        };
        _editor.LostFocus += (_, _) => CommitRename();
        LogicalChildren.Add(_editor);
        VisualChildren.Add(_editor);
        _editor.Measure(new Size(width, RowHeight + 2));
        _editor.Arrange(new Rect(x, RowTop(row) - 1, width, RowHeight + 2));
        Dispatcher.UIThread.Post(() =>
        {
            _editor?.Focus();
            _editor?.SelectAll();
        });
    }

    public bool IsRenaming => _editor is not null;

    private void CommitRename()
    {
        if (_editor is null || _editing is null)
        {
            return;
        }
        var node = _editing;
        var text = _editor.Text ?? string.Empty;
        RemoveEditor();
        if (text != node[0])
        {
            var args = new TreeListRenameEventArgs(node, text);
            RenameRequested?.Invoke(this, args);
        }
        Focus();
    }

    private void CancelRename()
    {
        RemoveEditor();
        Focus();
    }

    private void RemoveEditor()
    {
        if (_editor is null)
        {
            return;
        }
        var editor = _editor;
        _editor = null;
        _editing = null;
        VisualChildren.Remove(editor);
        LogicalChildren.Remove(editor);
        InvalidateVisual();
    }
}
