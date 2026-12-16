using Avalonia.Input.Platform;
using Eunomia.UI.Controls.Grid;

namespace Eunomia.UI.Shell;

/// <summary>
/// Selection aggregates in the status bar (roadmap Q.5): the active grid's (Data tab or the active query result), on the
/// right of panel 0; a click copies them.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Grid whose aggregates the status bar shows: the active query tab's result, or the Data tab's grid.</summary>
    private DataGridControl? AggregatesGrid() =>
        _tabs.ActiveQueryTab is not null ? ActiveQueryView?.ActiveGrid : ReferenceEquals(_tabs.SelectedItem, _tabs.DataTab) ? DataGrid : null;

    private void WatchAggregates(DataGridControl grid) =>
        grid.AggregatesChanged += (_, _) =>
        {
            if (ReferenceEquals(AggregatesGrid(), grid))
            {
                ShowAggregates();
            }
        };

    /// <summary>After a change of tab or of result: the aggregates of the grid now in front (or none).</summary>
    private void ShowAggregates() => _context.Status.Aggregates = AggregatesGrid()?.AggregatesText ?? string.Empty;

    private async Task CopyAggregatesAsync()
    {
        var text = _context.Status.Aggregates;
        if (text.Length > 0 && Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}
