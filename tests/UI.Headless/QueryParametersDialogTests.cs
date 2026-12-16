using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Eunomia.Engine.Sql;
using Eunomia.UI.Shell.Views;

namespace Eunomia.UI.Headless.Tests;

/// <summary>The Query parameters dialog (roadmap Q.7).</summary>
public sealed class QueryParametersDialogTests
{
    [AvaloniaFact(Timeout = UiTimeouts.Default)]
    public void ShowsTheRememberedValuesAndReturnsWhatIsTyped()
    {
        var previous = new Dictionary<string, QueryParameterValue>(StringComparer.OrdinalIgnoreCase)
        {
            ["ID"] = new("007", QueryParameterKind.Text),
            ["d"] = new("x", QueryParameterKind.Raw, IsNull: true),
        };
        var dialog = new QueryParametersDialog(["id", "d", "n"], previous);
        dialog.Show();
        var boxes = dialog.GetLogicalDescendants().OfType<TextBox>().ToList();
        var kinds = dialog.GetLogicalDescendants().OfType<ComboBox>().ToList();
        var nulls = dialog.GetLogicalDescendants().OfType<CheckBox>().ToList();

        Assert.Equal(["007", "x", string.Empty], boxes.Select(b => b.Text));
        Assert.Equal([true, false, true], boxes.Select(b => b.IsEnabled));
        Assert.False(kinds[1].IsEnabled);

        boxes[2].Text = "12";
        nulls[1].IsChecked = false;
        Assert.True(boxes[1].IsEnabled);
        kinds[1].SelectedIndex = 0;
        var values = dialog.Values();

        Assert.Equal(new QueryParameterValue("007", QueryParameterKind.Text), values["id"]);
        Assert.Equal(new QueryParameterValue("x"), values["D"]);
        Assert.Equal(new QueryParameterValue("12"), values["n"]);
        dialog.Close();
    }
}
