using Eunomia.App.Sessions;

namespace Eunomia.Infra.Settings.Tests;

/// <summary>The environment tag (Q.3) is saved with the session and files written before it load as "no environment".</summary>
public sealed class SessionEnvironmentStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eunomia-env-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string SessionsPath => Path.Combine(_dir, "sessions.json");

    [Fact]
    public void EnvironmentAndItsConfirmationSurviveARoundTrip()
    {
        var store = new JsonSessionStore(SessionsPath);
        store.Save(new SessionCatalog
        {
            Sessions =
            [
                new SessionDefinition { Name = "prod", Environment = SessionEnvironment.Production, ConfirmOnProduction = false },
                new SessionDefinition { Name = "stage", Environment = SessionEnvironment.Staging, Color = 0x123456 },
            ],
        });

        var json = File.ReadAllText(SessionsPath);
        Assert.Contains("\"Production\"", json, StringComparison.Ordinal);

        var loaded = new JsonSessionStore(SessionsPath).Load().Sessions;
        var prod = loaded.Single(s => s.Name == "prod");
        Assert.Equal(SessionEnvironment.Production, prod.Environment);
        Assert.False(prod.ConfirmOnProduction);
        var stage = loaded.Single(s => s.Name == "stage");
        Assert.Equal(SessionEnvironment.Staging, stage.Environment);
        Assert.True(stage.ConfirmOnProduction);
        Assert.Equal(0x123456u, stage.DisplayColor);
        // The computed properties are not written to the file.
        Assert.DoesNotContain("displayColor", json, StringComparison.Ordinal);
        Assert.DoesNotContain("asksBeforeWrites", json, StringComparison.Ordinal);
    }

    [Fact]
    public void FileWithoutTheFieldsLoadsAsNoEnvironment()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SessionsPath, "{ \"sessions\": [ { \"name\": \"old\", \"host\": \"db.local\" } ] }");

        var old = new JsonSessionStore(SessionsPath).Load().Sessions.Single();

        Assert.Equal(SessionEnvironment.None, old.Environment);
        Assert.True(old.ConfirmOnProduction);
        Assert.Null(old.DisplayColor);
        Assert.False(old.AsksBeforeWrites);
    }
}
