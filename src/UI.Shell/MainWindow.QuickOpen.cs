using Eunomia.App.Search;
using Eunomia.Drivers.Abstractions;
using Eunomia.UI.Controls.Tree;
using Eunomia.UI.Shell.Views;

namespace Eunomia.UI.Shell;

/// <summary>
/// Quick open (Go to ▸ Quick open, Ctrl+Shift+O; roadmap Q.6). Ctrl+P, the roadmap's first idea, is HeidiSQL's Print
/// (<c>actPrintList</c>), kept for fidelity. The entries are read once from the metadata caches of the open sessions (the
/// ones the tree and completion fill): databases, and the objects of the databases already loaded; nothing goes to the
/// server while typing. The chosen entry is focused in the tree, which runs the usual navigation (<c>USE</c>, definition),
/// and then its tab is shown even over a query tab: Data for tables and views (Table with "Open tables in the Data tab"
/// off), the editor (Table tab) for routines, triggers and events, Database for a database.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Open quick open dialog (tests).</summary>
    internal QuickOpenWindow? QuickOpen { get; private set; }

    private void InitQuickOpen()
    {
        _context.Commands.SetHandler("goto.quickOpen", _ => new ValueTask(QuickOpenAsync()));
    }

    private async Task QuickOpenAsync()
    {
        var open = Sessions?.Connector.Open ?? [];
        var items = QuickOpenSearch.Collect(open.Select(o => (o.Id, o.Name, o.Metadata)));
        var dialog = new QuickOpenWindow(items);
        QuickOpen = dialog;
        QuickOpenItem? chosen;
        try
        {
            chosen = await dialog.ShowDialog<QuickOpenItem?>(this);
        }
        finally
        {
            QuickOpen = null;
        }
        if (chosen is not null)
        {
            await OpenQuickOpenItemAsync(chosen);
        }
    }

    private async Task OpenQuickOpenItemAsync(QuickOpenItem item)
    {
        if (item.Object is not { } obj)
        {
            if (!_sessionNodes.TryGetValue(item.SessionId, out var session)
                || session.Children?.FirstOrDefault(n => n.Kind == TreeNodeKind.Database && n.Name == item.Database) is not { } dbNode)
            {
                LogInfo($"Database \"{item.Database}\" not found in the database tree.");
                return;
            }
            _tree.Tree.FocusedNode = dbNode;
            _tabs.SelectedItem = _tabs.DatabaseTab;
            _tree.Tree.Focus();
            return;
        }
        if (!await FocusTreeObjectAsync(item.SessionId, obj))
        {
            LogInfo($"\"{obj.Schema}.{obj.Name}\" not found in the database tree (refresh it with F5).");
            return;
        }
        var showData = _context.Settings.Tree.OpenTablesInDataTab && obj.Kind is DbObjectKind.Table or DbObjectKind.View;
        _tabs.SelectedItem = showData ? _tabs.DataTab : _tabs.TableTab;
        _tree.Tree.Focus();
    }
}
