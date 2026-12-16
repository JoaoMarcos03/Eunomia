using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Eunomia.App.Objects;
using Eunomia.App.Search;
using Eunomia.App.Settings;
using Eunomia.UI.Controls.Common.Input;
using Eunomia.UI.Controls.Tree;
using Eunomia.UI.Shell;
using Eunomia.UI.Shell.Views;
using static Eunomia.UI.Headless.Tests.RealServer;

namespace Eunomia.UI.Headless.Tests;

/// <summary>
/// Filter boxes: a clear button on the right as in HeidiSQL, and the bottom filter panel also on the table editor columns
/// and on the Host sub-tabs, with the right rows when the view is filtered.
/// </summary>
public sealed class FilterBoxTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static TreeNode Child(TreeNode parent, string name) => parent.Children!.Single(n => n.Name == name);

    [AvaloniaFact]
    public void ClearButtonShowsOnlyWithTextAndClearsTheBox()
    {
        var tree = new DatabaseTreeView();
        var window = new Window { Content = tree, Width = 300, Height = 200 };
        window.Show();
        foreach (var box in new[] { tree.DatabaseFilterBox, tree.TableFilterBox })
        {
            var clear = Assert.IsType<Button>(FilterBoxes.ClearButtonOf(box));
            Assert.False(clear.IsVisible);
            box.Text = "app_.*;log_\\d";
            Assert.True(clear.IsVisible);
            Assert.False(clear.Focusable);
            Assert.Equal(FilterBoxes.ClearCaption, Avalonia.Automation.AutomationProperties.GetName(clear));
            Click(clear);
            Assert.Equal(string.Empty, box.Text);
            Assert.False(clear.IsVisible);
            Assert.True(box.IsFocused);
        }

        // The main window's bottom filter panel has the same button.
        var shell = new MainWindow(TestShell.CreateContext());
        shell.Show();
        shell.LocalFilterBox.Text = "x";
        Assert.True(FilterBoxes.ClearButtonOf(shell.LocalFilterBox)!.IsVisible);
        shell.Close();
        window.Close();
    }

    [AvaloniaFact(Timeout = UiTimeouts.Default)]
    public async Task BottomFilterWorksOnTableEditorColumnsAndHostSubTabs()
    {
        var cs = ConnectionString();
        Assert.SkipWhen(cs is null, "No test server.");
        using var culture = new CultureScope(CultureInfo.InvariantCulture);
        var db = NewDatabaseName("eunomia_fb_");
        await ExecAsync(cs, $"CREATE DATABASE `{db}`; CREATE TABLE `{db}`.products (id INT PRIMARY KEY, name VARCHAR(40), shipping_rates LONGTEXT COMMENT 'rates', created DATETIME);");
        try
        {
            var (window, _, session, _, _) = CreateShell(cs, db);
            Assert.True(await window.ConnectAsync(window, session, null));
            var model = window.Tree.Tree.Model!;
            var root = await WaitAsync(() => model.Roots.FirstOrDefault());
            var dbNode = await WaitAsync(() => root.Children?.FirstOrDefault(n => n.Name == db));
            await model.ExpandAsync(dbNode);
            window.Tree.Tree.FocusedNode = Child(dbNode, "products");
            await WaitAsync(() => ReferenceEquals(window.Tabs.SelectedItem, window.Tabs.DataTab) ? "ok" : null);
            window.Tabs.SelectedItem = window.Tabs.TableTab;
            var editor = await WaitAsync(() => window.TableEditor);
            Dispatcher.UIThread.RunJobs();

            // Before, with the Table tab showing, the filter did nothing. Plain text by default, with terms separated by ';'.
            Assert.Equal("Text to find  (a;b → a or b,  \\; → ;)", window.LocalFilterBox.PlaceholderText);
            window.LocalFilterBox.Text = "shipping";
            await window.ApplyLocalFilterAsync();
            Assert.Equal(["shipping_rates"], editor.VisibleColumnNames);
            Assert.Equal("1 out of 4 matching. 3 hidden.", window.LocalFilterInfo.Text);
            window.LocalFilterBox.Text = "CREATED ; ates";
            await window.ApplyLocalFilterAsync();
            Assert.Equal(["shipping_rates", "created"], editor.VisibleColumnNames);

            // .* : each term is a regular expression.
            window.LocalFilterRegexButton.IsChecked = true;
            Assert.Equal("Regular expression  (a;b → a or b,  \\; → ;)", window.LocalFilterBox.PlaceholderText);
            window.LocalFilterBox.Text = "^(id|rates)$";
            // TextChanged (which stores the list's text) arrives later, as when typing.
            Dispatcher.UIThread.RunJobs();
            await window.ApplyLocalFilterAsync();
            Assert.Equal(["id", "shipping_rates"], editor.VisibleColumnNames);

            // A new column goes through the active filter.
            editor.Design.Columns.Add(new ColumnDesign { Name = "id", DataType = "INT" });
            editor.Refresh();
            Assert.Equal(["id", "shipping_rates", "id"], editor.VisibleColumnNames);
            editor.Design.Columns.RemoveAt(4);
            editor.Refresh();

            // The text is kept per tab: the box is empty in the Data tab; back in the Table tab the filter returns, applied
            // to the rebuilt editor.
            window.ShowDataTab();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, window.LocalFilterBox.Text);
            window.Tabs.SelectedItem = window.Tabs.TableTab;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("^(id|rates)$", window.LocalFilterBox.Text);
            editor = await WaitAsync(() => window.TableEditor);
            Assert.Equal(["id", "shipping_rates"], editor.VisibleColumnNames);

            // The clear button shows everything at once (without waiting the 500 ms).
            Click(FilterBoxes.ClearButtonOf(window.LocalFilterBox)!);
            Assert.Equal(4, editor.VisibleColumnNames.Count);
            Assert.Equal(string.Empty, window.LocalFilterInfo.Text);

            // Host: the filter goes to the visible sub-tab (before, Variables and Status filtered the Databases list).
            window.Tree.Tree.FocusedNode = root;
            await WaitAsync(() => ReferenceEquals(window.Tabs.SelectedItem, window.Tabs.HostTab) ? "ok" : null);
            var host = window.HostView;
            await WaitAsync(() => host.DatabaseList.Roots.FirstOrDefault(n => n[0] == db));
            host.SelectedItem = host.VariablesTab;
            await WaitAsync(() => host.VariableList.Roots.FirstOrDefault(n => n[0] == "version"));
            Dispatcher.UIThread.RunJobs();
            var databases = host.DatabaseList.VisibleNodes.Count;
            window.LocalFilterBox.Text = "^version$";
            await window.ApplyLocalFilterAsync();
            Assert.Equal(["version"], host.VariableList.VisibleNodes.Select(n => n[0]));
            Assert.Equal(databases, host.DatabaseList.VisibleNodes.Count);
            host.SelectedItem = host.StatusTab;
            await WaitAsync(() => host.StatusList.Roots.FirstOrDefault(n => n[0] == "Uptime"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, window.LocalFilterBox.Text);
            window.LocalFilterBox.Text = "^uptime$";
            await window.ApplyLocalFilterAsync();
            Assert.Equal(["Uptime"], host.StatusList.VisibleNodes.Select(n => n[0]));
            window.Close();
        }
        finally
        {
            await ExecAsync(cs, $"DROP DATABASE IF EXISTS `{db}`");
        }
    }

    [AvaloniaFact(Timeout = UiTimeouts.Default)]
    public async Task WithTheFilterPanelSearchQuickFilterUsesTheRightRowAndNextBringsMoreMatchingRows()
    {
        var cs = ConnectionString();
        Assert.SkipWhen(cs is null, "No test server.");
        using var culture = new CultureScope(CultureInfo.InvariantCulture);
        var db = NewDatabaseName("eunomia_fq_");
        await ExecAsync(cs, $"CREATE DATABASE `{db}`; CREATE TABLE `{db}`.t (id INT PRIMARY KEY, name VARCHAR(20)); " +
            $"INSERT INTO `{db}`.t VALUES (1, 'ana'), (2, 'rui'), (3, 'eva'), (4, 'rita'), (5, 'ze'), (6, 'bob');");
        try
        {
            var settings = new AppSettings();
            settings.Data.RowsPerStep = 4;
            var (window, context, session, _, _) = CreateShell(cs, db, settings);
            Assert.True(await window.ConnectAsync(window, session, null));
            var model = window.Tree.Tree.Model!;
            var root = await WaitAsync(() => model.Roots.FirstOrDefault());
            var dbNode = await WaitAsync(() => root.Children?.FirstOrDefault(n => n.Name == db));
            await model.ExpandAsync(dbNode);
            window.ShowDataTab();
            window.Tree.Tree.FocusedNode = Child(dbNode, "t");
            await WaitAsync(() => window.DataGrid.RowCount == 4 ? "ok" : null);

            // Find (Ctrl+F) does not find "bob" in the 4 rows loaded: No leaves the grid as it is; Yes searches the whole
            // table through the filter panel, on the server, and finds it without Next or Show all.
            window.SearchDialogOverride = (_, _, targets, target) => new SearchRequest(new SearchOptions { Find = "bob" }, target, false);
            string? question = null;
            window.SearchWholeTableOverride = q =>
            {
                question = q;
                return false;
            };
            window.DataGrid.Focus();
            Assert.True(await context.Commands.ExecuteAsync("search.find"));
            Assert.Equal("\"bob\" was not found in the 4 rows loaded.\n\nSearch the whole table on the server? The grid shows the matching rows, with the text in the filter panel.", question);
            Assert.Equal(4, window.DataGrid.RowCount);
            Assert.Null(window.DataBrowser!.Options.Search);
            window.SearchWholeTableOverride = _ => true;
            Assert.True(await context.Commands.ExecuteAsync("search.find"));
            await WaitAsync(() => window.DataGrid.RowCount == 1 && window.DataGrid.GetDisplayText(0, 1) == "bob" ? "ok" : null);
            Assert.Equal("bob", window.LocalFilterBox.Text);
            Assert.True(window.FilterPanel.IsVisible);

            // With every matching row loaded there is nothing more to offer.
            question = null;
            window.SearchWholeTableOverride = q =>
            {
                question = q;
                return true;
            };
            window.SearchDialogOverride = (_, _, targets, target) => new SearchRequest(new SearchOptions { Find = "zzz" }, target, false);
            Assert.True(await context.Commands.ExecuteAsync("search.find"));
            Assert.Null(question);

            // Only "rui" and "rita", and grid row 0 is "rui".
            window.LocalFilterBox.Text = "r";
            await window.ApplyLocalFilterAsync();
            await WaitAsync(() => window.DataGrid.RowCount == 2 && window.LocalFilterInfo.Text == "2 matching rows." ? "ok" : null);
            window.DataGrid.Focus();
            window.DataGrid.Selection.Focus(0, 1);
            Assert.True(await context.Commands.ExecuteAsync("quickFilter.focused1"));
            await WaitAsync(() => window.DataBrowser!.Options.Filter == "`name` IN ('rui')" && window.DataGrid.RowCount == 1 ? "ok" : null);
            // Removing the WHERE filter keeps the search.
            Assert.True(await context.Commands.ExecuteAsync("filter.remove"));
            await WaitAsync(() => window.DataBrowser!.Options.Filter is null && window.DataGrid.RowCount == 2 ? "ok" : null);
            Assert.Equal("r", window.LocalFilterBox.Text);

            // Next brings more matching rows: 5 of the 6 have an a, an e or a u ("bob" does not).
            window.LocalFilterBox.Text = "a;e;u";
            await window.ApplyLocalFilterAsync();
            await WaitAsync(() => window.DataGrid.RowCount == 4 && window.DataBrowser!.CanLoadMore ? "ok" : null);
            Assert.True(await context.Commands.ExecuteAsync("data.showNext"));
            await WaitAsync(() => window.DataGrid.RowCount == 5 && window.LocalFilterInfo.Text == "5 matching rows." ? "ok" : null);
            Assert.Equal("a;e;u", window.LocalFilterBox.Text);
            Assert.Equal(4, window.DataGrid.Selection.FocusedRow);
            Assert.Equal("ze", window.DataGrid.GetDisplayText(4, 1));

            // The clear button: every row again, as many as were requested.
            Click(FilterBoxes.ClearButtonOf(window.LocalFilterBox)!);
            await WaitAsync(() => window.DataGrid.RowCount == 6 && window.DataBrowser!.Options.Search is null ? "ok" : null);
            Assert.Equal(string.Empty, window.LocalFilterInfo.Text);
            window.Close();
        }
        finally
        {
            await ExecAsync(cs, $"DROP DATABASE IF EXISTS `{db}`");
        }
    }
}
