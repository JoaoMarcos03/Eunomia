using Eunomia.App.Sessions;
using Eunomia.Engine.Sql;
using Eunomia.Engine.Sql.Splitting;
using Eunomia.UI.Shell.Views;

namespace Eunomia.UI.Shell;

/// <summary>Query parameters <c>:name</c> of the query tab (roadmap Q.7).</summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// Asks for the values of the <c>:name</c> parameters of the statements about to run and puts them in as literals of
    /// the session dialect. Returns the statements and the batch text unchanged when there are no parameters, and null
    /// when the dialog is cancelled (nothing runs). The values are remembered per tab and name.
    /// </summary>
    private async Task<(IReadOnlyList<SqlStatement> Statements, string Text)?> BindQueryParametersAsync(
        QueryTabState state, OpenSession session, IReadOnlyList<SqlStatement> statements, string text)
    {
        // Where a string ends, for finding the parameters (the literals are the same in both modes). Once the dialect
        // exposes the session's NO_BACKSLASH_ESCAPES, this is that value; until then, MySQL's default.
        const bool backslashEscapes = true;
        var names = QueryParameters.Names(statements.SelectMany(s => QueryParameters.Find(s.Text, backslashEscapes)));
        if (names.Count == 0)
        {
            return (statements, text);
        }
        if (session.Host.ServerServices?.Dialect is not { } dialect)
        {
            return null;
        }
        if (await QueryParametersDialog.ShowAsync(this, names, state.ParameterValues) is not { } values)
        {
            return null;
        }
        foreach (var (name, value) in values)
        {
            state.ParameterValues[name] = value;
        }
        string Bind(string sql) => QueryParameters.Substitute(sql, values, dialect.StringLiteral, backslashEscapes);
        return ([.. statements.Select(s => s with { Text = Bind(s.Text) })], Bind(text));
    }
}
