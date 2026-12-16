using Avalonia.Headless.XUnit;
using Eunomia.App.Sessions;
using MySqlConnector;
using static Eunomia.UI.Headless.Tests.RealServer;

namespace Eunomia.UI.Headless.Tests;

/// <summary>Environment tag (Q.3): a Production session asks before a write from the editor; Development does not.</summary>
public sealed class EnvironmentConfirmationTests
{
    [AvaloniaTheory(Timeout = UiTimeouts.Default)]
    [InlineData(SessionEnvironment.Production, true, 1)]
    [InlineData(SessionEnvironment.Production, false, 0)]
    [InlineData(SessionEnvironment.Development, true, 0)]
    public async Task OnlyProductionAsksBeforeAnInsert(SessionEnvironment environment, bool confirmOnProduction, int expectedQuestions)
    {
        var cs = ConnectionString();
        Assert.SkipWhen(cs is null, "No test server.");
        var db = NewDatabaseName("eunomia_env_");
        await ExecAsync(cs, $"CREATE DATABASE `{db}`; CREATE TABLE `{db}`.t (id INT AUTO_INCREMENT PRIMARY KEY);");
        try
        {
            var (window, context, session, _, _) = CreateShell(cs, db);
            session.Environment = environment;
            session.ConfirmOnProduction = confirmOnProduction;
            var questions = 0;
            string? message = null;
            window.ConfirmOverride = (_, text, _) =>
            {
                questions++;
                message = text;
                return Task.FromResult((true, false));
            };
            Assert.True(await window.ConnectAsync(window, session, null));
            await WaitAsync(() => window.Tree.Tree.Model!.Roots.FirstOrDefault());
            window.Tabs.SelectedItem = window.Tabs.QueryTabs[0].Item;

            // A read never asks.
            window.SqlEditor.Text = $"SELECT COUNT(*) FROM `{db}`.t";
            await context.Commands.ExecuteAsync("query.run");
            Assert.Equal(0, questions);

            window.SqlEditor.Text = $"INSERT INTO `{db}`.t () VALUES ()";
            await context.Commands.ExecuteAsync("query.run");

            Assert.Equal(expectedQuestions, questions);
            if (expectedQuestions > 0)
            {
                Assert.Contains("[production]", message, StringComparison.Ordinal);
            }
            await using (var connection = new MySqlConnection(cs))
            {
                await connection.OpenAsync();
                await using var cmd = new MySqlCommand($"SELECT COUNT(*) FROM `{db}`.t", connection);
                Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
            }
            window.Close();
        }
        finally
        {
            await ExecAsync(cs, $"DROP DATABASE IF EXISTS `{db}`");
        }
    }
}
