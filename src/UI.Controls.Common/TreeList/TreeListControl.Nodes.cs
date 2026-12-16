using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Eunomia.UI.Controls.Common.Icons;
using Eunomia.UI.Controls.Common.Input;
using Eunomia.UI.Controls.Common.Theming;

namespace Eunomia.UI.Controls.Common.TreeList;

public sealed partial class TreeListControl
{
    private void EnsureVisible(TreeListNode node)
    {
        var index = _visible.IndexOf(node);
        if (index < 0)
        {
            return;
        }
        if (index < _topRow)
        {
            TopRow = index;
        }
        else if (index >= _topRow + ViewportRows)
        {
            TopRow = index - ViewportRows + 1;
        }
    }

    private void ExpandParents(TreeListNode node)
    {
        var changed = false;
        for (var p = node.Parent; p is not null; p = p.Parent)
        {
            if (!p.IsExpanded)
            {
                p.IsExpanded = true;
                changed = true;
            }
        }
        if (changed)
        {
            Rebuild();
        }
    }

    private void ApplySort()
    {
        if (_sortColumn < 0 || _sortColumn >= Columns.Count)
        {
            return;
        }
        var column = Columns[_sortColumn];
        var compare = column.Compare ?? CompareNatural;
        Comparison<TreeListNode> comparison = (a, b) =>
        {
            if (GroupsFirst && a.IsGroup != b.IsGroup)
            {
                return a.IsGroup ? -1 : 1;
            }
            var result = CompareKeys(a, b, _sortColumn) ?? compare(a[_sortColumn], b[_sortColumn]);
            return _sortDescending ? -result : result;
        };
        _roots.Sort(comparison);
        foreach (var r in _roots)
        {
            r.Sort(comparison);
        }
    }

    /// <summary>Sort keys: with a key on both, compares them; with a key on only one, the empty one comes first.</summary>
    private static int? CompareKeys(TreeListNode a, TreeListNode b, int column)
    {
        IComparable? x = null;
        IComparable? y = null;
        a.SortKeys?.TryGetValue(column, out x);
        b.SortKeys?.TryGetValue(column, out y);
        if (x is null && y is null)
        {
            return null;
        }
        if (x is null || y is null)
        {
            return x is null ? -1 : 1;
        }
        return x.CompareTo(y);
    }

    /// <summary>Numbers as numbers, the rest as case-insensitive text.</summary>
    public static int CompareNatural(string a, string b)
    {
        if (double.TryParse(a, NumberStyles.Float, CultureInfo.CurrentCulture, out var x) && double.TryParse(b, NumberStyles.Float, CultureInfo.CurrentCulture, out var y))
        {
            return x.CompareTo(y);
        }
        return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
    }

    private void Rebuild()
    {
        _visible.Clear();
        foreach (var root in _roots)
        {
            Add(root);
        }
        if (_focused is not null && !_visible.Contains(_focused))
        {
            _focused = null;
        }
        TopRow = _topRow;
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Add(TreeListNode node)
    {
        if (_filter is not null && !Matches(node))
        {
            return;
        }
        _visible.Add(node);
        if (node.IsExpanded || _filter is not null)
        {
            foreach (var child in node.Children)
            {
                Add(child);
            }
        }
    }

    private bool Matches(TreeListNode node) => _filter!(node) || node.Children.Any(Matches);
}
