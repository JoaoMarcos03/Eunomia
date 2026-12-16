using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Eunomia.Engine.Sql;
using Eunomia.UI.Controls.Common.Accessibility;
using Eunomia.UI.Controls.Common.Brand;
using Eunomia.UI.Controls.Common.Theming;

namespace Eunomia.UI.Shell.Views;

/// <summary>
/// Query parameters (roadmap Q.7): one row per <c>:name</c> with the value, how it goes into the SQL (Auto: a number as
/// is, anything else as text; Text; Raw SQL) and NULL. Cancel returns null and the query does not run.
/// </summary>
public sealed class QueryParametersDialog : Window
{
    private static readonly string[] Kinds = ["Auto", "Text", "Raw SQL"];

    private readonly List<(string Name, TextBox Value, ComboBox Kind, CheckBox Null)> _rows = [];

    public QueryParametersDialog(IReadOnlyList<string> names, IReadOnlyDictionary<string, QueryParameterValue> previous)
    {
        Icon = BrandAssets.WindowIcon;
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(previous);
        Title = "Query parameters";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = UiFonts.Ui;
        FontSize = 12;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        for (var r = 0; r < names.Count; r++)
        {
            var name = names[r];
            var old = previous.TryGetValue(name, out var v) ? v : null;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = ":" + name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
            var value = new TextBox { Text = old?.Text ?? string.Empty, Margin = new Thickness(0, 4, 8, 4), FontFamily = UiFonts.Monospace, IsEnabled = old is not { IsNull: true } }.Named("Value of " + name);
            var kind = new ComboBox { ItemsSource = Kinds, SelectedIndex = (int)(old?.Kind ?? QueryParameterKind.Auto), Width = 96, Margin = new Thickness(0, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center }.Named("Kind of " + name);
            var isNull = new CheckBox { Content = "NULL", IsChecked = old?.IsNull ?? false, VerticalAlignment = VerticalAlignment.Center }.Named("NULL for " + name);
            isNull.IsCheckedChanged += (_, _) =>
            {
                value.IsEnabled = isNull.IsChecked != true;
                kind.IsEnabled = value.IsEnabled;
            };
            kind.IsEnabled = value.IsEnabled;
            Place(grid, label, r, 0);
            Place(grid, value, r, 1);
            Place(grid, kind, r, 2);
            Place(grid, isNull, r, 3);
            _rows.Add((name, value, kind, isNull));
        }
        if (_rows.Count > 0)
        {
            var first = _rows[0].Value;
            first.AttachedToVisualTree += (_, _) =>
            {
                first.Focus();
                first.SelectAll();
            };
        }

        var ok = new Button { Content = "Run", MinWidth = 75, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 75, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Close(Values());
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Values for the parameters (Auto: a number as is, anything else as text):", Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(new ScrollViewer { Content = grid, MaxHeight = 420 });
        panel.Children.Add(buttons);
        Content = panel;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close(null);
            }
        };
    }

    /// <summary>The values as typed, by name.</summary>
    public IReadOnlyDictionary<string, QueryParameterValue> Values() =>
        _rows.ToDictionary(
            r => r.Name,
            r => new QueryParameterValue(r.Value.Text ?? string.Empty, (QueryParameterKind)Math.Max(0, r.Kind.SelectedIndex), r.Null.IsChecked == true),
            StringComparer.OrdinalIgnoreCase);

    private static void Place(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    public static Task<IReadOnlyDictionary<string, QueryParameterValue>?> ShowAsync(Window owner, IReadOnlyList<string> names, IReadOnlyDictionary<string, QueryParameterValue> previous) =>
        new QueryParametersDialog(names, previous).ShowDialog<IReadOnlyDictionary<string, QueryParameterValue>?>(owner);
}
