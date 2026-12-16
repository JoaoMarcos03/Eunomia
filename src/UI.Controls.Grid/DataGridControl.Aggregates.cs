namespace Eunomia.UI.Controls.Grid;

/// <summary>
/// Status bar aggregates of the selection (roadmap Q.5): with 2 or more selected rows, the values of the focused column
/// are aggregated off the UI thread (<see cref="SelectionAggregator"/>), cancelled by the next change of selection and
/// capped at <see cref="AggregateLimit"/> cells, so a Ctrl+A on millions of rows never freezes the grid.
/// </summary>
public sealed partial class DataGridControl
{
    /// <summary>Wait after the last selection change before reading (Shift+arrows held down).</summary>
    private static readonly TimeSpan AggregateDelay = TimeSpan.FromMilliseconds(60);

    private CancellationTokenSource? _aggregatesCts;

    /// <summary>Aggregates of the current selection, or <c>null</c> (fewer than 2 rows, nothing loaded, still computing the first time).</summary>
    public SelectionAggregates? Aggregates { get; private set; }

    /// <summary>Status bar text of <see cref="Aggregates"/>, empty without them.</summary>
    public string AggregatesText => Aggregates?.Format(Culture) ?? string.Empty;

    /// <summary>Cells read at most per selection.</summary>
    public long AggregateLimit { get; set; } = SelectionAggregator.DefaultLimit;

    /// <summary>The computation in progress (for tests).</summary>
    public Task PendingAggregates { get; private set; } = Task.CompletedTask;

    /// <summary><see cref="Aggregates"/> changed (on the UI thread).</summary>
    public event EventHandler? AggregatesChanged;

    private void HookSelectionAggregates()
    {
        Selection.Changed += (_, _) => ScheduleAggregates();
        Edits.RowCommitted += (_, _) => ScheduleAggregates();
    }

    private void ScheduleAggregates()
    {
        _aggregatesCts?.Cancel();
        _aggregatesCts = null;
        var source = _source;
        var column = Selection.FocusedColumn;
        var rows = RowCount;
        if (source is null || Selection.Count < 2 || column >= source.Schema.Count)
        {
            SetAggregates(null);
            PendingAggregates = Task.CompletedTask;
            return;
        }
        var ranges = Selection.Ranges.Where(r => r.Start < rows).Select(r => (r.Start, Math.Min(r.End, rows - 1))).ToList();
        var overrides = Edits.ValuesOf(column);
        var limit = AggregateLimit;
        var cts = new CancellationTokenSource();
        _aggregatesCts = cts;
        PendingAggregates = RunAsync(cts.Token);

        async Task RunAsync(CancellationToken token)
        {
            SelectionAggregates? result;
            try
            {
                result = await Task.Run(
                    async () =>
                    {
                        await Task.Delay(AggregateDelay, token).ConfigureAwait(false);
                        return await SelectionAggregator.ComputeAsync(source, ranges, column, overrides, limit, token).ConfigureAwait(false);
                    },
                    token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
            {
                // The result was closed or replaced meanwhile: nothing to show.
                result = null;
            }
            if (!token.IsCancellationRequested)
            {
                SetAggregates(result);
            }
        }
    }

    private void SetAggregates(SelectionAggregates? value)
    {
        if (Equals(Aggregates, value))
        {
            return;
        }
        Aggregates = value;
        AggregatesChanged?.Invoke(this, EventArgs.Empty);
    }
}
