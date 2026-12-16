using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Eunomia.App.Sessions;
using Eunomia.UI.Controls.Grid;

namespace Eunomia.UI.Shell;

/// <summary>
/// Environment tags per session (roadmap Q.3): the tag's colour on the Data tab header (the query tabs, the tree and the
/// grids take it through <see cref="OpenSession.Color"/>), the tag next to the session name, and on Production a
/// confirmation before saving grid edits (the editor, Run SQL file and the imports go through
/// <see cref="ConfirmWritesAsync"/> or the query run's own check).
/// </summary>
public sealed partial class MainWindow
{
    private const string DataTabSessionBar = "dataTabSessionBar";

    /// <summary>" [production]" after a session's name, or empty when it has no environment.</summary>
    internal static string EnvironmentTag(SessionDefinition? definition) =>
        definition is not null && SessionEnvironments.Label(definition.Environment) is { } label ? $" [{label}]" : string.Empty;

    /// <summary>Colour bar of the Data tab's session in its header, with the session and environment in the tooltip.</summary>
    private void ShowDataTabSession(OpenSession session)
    {
        if (_tabs.DataTab.Header is not StackPanel header)
        {
            return;
        }
        var bar = header.Children.OfType<Border>().FirstOrDefault(b => b.Name == DataTabSessionBar);
        if (bar is null)
        {
            bar = new Border { Name = DataTabSessionBar, Width = 4, Height = 14, CornerRadius = new Avalonia.CornerRadius(1), VerticalAlignment = VerticalAlignment.Center };
            header.Children.Insert(0, bar);
        }
        bar.IsVisible = session.Color is not null;
        bar.Background = session.Color is { } rgb ? new SolidColorBrush(Color.FromUInt32(0xFF000000 | rgb)) : null;
        ToolTip.SetTip(_tabs.DataTab, "Session: " + session.Name + EnvironmentTag(session.Definition));
    }

    /// <summary>Before a grid row is saved (Data tab or editable query result): asks on sessions that confirm writes.</summary>
    private async Task<bool> ConfirmRowSaveAsync(OpenSession session, GridRowCommit commit)
    {
        if (!session.Definition.AsksBeforeWrites)
        {
            return true;
        }
        var question = commit.IsInsert ? "Insert the new row?" : "Save the changes to this row?";
        return (await ConfirmAsync("Confirm changes", question + SessionLine(session))).Ok;
    }
}
