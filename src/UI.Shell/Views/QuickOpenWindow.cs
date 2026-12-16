using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Eunomia.App.Search;
using Eunomia.UI.Controls.Common.Accessibility;
using Eunomia.UI.Controls.Common.Brand;
using Eunomia.UI.Controls.Common.Text;
using Eunomia.UI.Controls.Common.Theming;

namespace Eunomia.UI.Shell.Views;

/// <summary>
/// Quick open (Go to ▸ Quick open, Ctrl+Shift+O; roadmap Q.6): a search box above the best matches among the databases and
/// objects of every open session, each with its kind and where it lives (session › database). The entries come from
/// the metadata caches when the dialog opens; typing only filters them (<see cref="QuickOpenSearch"/>). ↑/↓ choose,
/// Enter or double click close with the entry, Esc closes with nothing.
/// </summary>
public sealed class QuickOpenWindow : Window
{
    private readonly IReadOnlyList<QuickOpenItem> _items;
    private readonly TextBox _search = new TextBox { PlaceholderText = "Type part of a name (db.name narrows the database)", Name = "quickOpenSearch" }.Named("Object name");
    private readonly ListBox _list = new ListBox { Name = "quickOpenList" }.Named("Objects");

    public QuickOpenWindow(IReadOnlyList<QuickOpenItem> items)
    {
        Icon = BrandAssets.WindowIcon;
        _items = items ?? throw new ArgumentNullException(nameof(items));
        Title = "Quick open";
        Width = 620;
        Height = 420;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = UiFonts.Ui;
        FontSize = 12;

        // The property change is synchronous (TextChanged arrives later, dispatched).
        _search.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                Fill();
            }
        };
        _search.KeyDown += OnSearchKeyDown;
        _search.AttachedToVisualTree += (_, _) => _search.Focus();
        _list.DoubleTapped += (_, _) => Accept();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Accept();
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(null);
            }
        };
        var root = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(_search, Dock.Top);
        _list.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(_search);
        if (items.Count == 0)
        {
            var empty = Themed.Bind(LiteralText.Of("No session is open, or nothing has been loaded yet."), TextBlock.ForegroundProperty, "text.muted");
            empty.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(empty, Dock.Top);
            root.Children.Add(empty);
        }
        root.Children.Add(_list);
        Content = root;
        Fill();
    }

    public TextBox SearchBox => _search;

    /// <summary>Entries shown, in order (tests).</summary>
    public IReadOnlyList<QuickOpenItem> Shown => [.. _list.Items.OfType<ListBoxItem>().Select(i => (QuickOpenItem)i.Tag!)];

    /// <summary>Closes with the chosen entry (the first one, if none is chosen).</summary>
    public void Accept()
    {
        var item = _list.SelectedItem as ListBoxItem ?? _list.Items.OfType<ListBoxItem>().FirstOrDefault();
        if (item?.Tag is QuickOpenItem match)
        {
            Close(match);
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        var count = _list.ItemCount;
        switch (e.Key)
        {
            case Key.Down when count > 0:
                _list.SelectedIndex = Math.Min(count - 1, _list.SelectedIndex + 1);
                _list.ScrollIntoView(_list.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Up when count > 0:
                _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
                _list.ScrollIntoView(_list.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                Accept();
                break;
        }
    }

    private void Fill()
    {
        _list.Items.Clear();
        foreach (var match in QuickOpenSearch.Filter(_items, _search.Text))
        {
            _list.Items.Add(Row(match.Item));
        }
        _list.SelectedIndex = _list.ItemCount > 0 ? 0 : -1;
    }

    private static ListBoxItem Row(QuickOpenItem item)
    {
        var row = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        right.Children.Add(Themed.Bind(LiteralText.Of(item.KindLabel), TextBlock.ForegroundProperty, "text.muted"));
        var location = LiteralText.Of(item.Location);
        location.MaxWidth = 240;
        location.TextTrimming = TextTrimming.CharacterEllipsis;
        right.Children.Add(location);
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        var name = LiteralText.Of(item.Name);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        row.Children.Add(name);
        return new ListBoxItem { Content = row, Tag = item, Padding = new Thickness(6, 3) }.Named($"{item.Name} ({item.KindLabel}, {item.Location})");
    }
}
