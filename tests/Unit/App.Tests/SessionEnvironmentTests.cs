using Eunomia.App.Sessions;

namespace Eunomia.App.Tests;

/// <summary>Environment tag (Q.3): default colours and the confirmation before writes, which only Production adds.</summary>
public sealed class SessionEnvironmentTests
{
    [Theory]
    [InlineData(SessionEnvironment.None, false)]
    [InlineData(SessionEnvironment.Development, false)]
    [InlineData(SessionEnvironment.Staging, false)]
    [InlineData(SessionEnvironment.Production, true)]
    public void OnlyProductionAsksBeforeWrites(SessionEnvironment environment, bool asks)
    {
        var s = new SessionDefinition { Environment = environment };
        Assert.Equal(asks, s.AsksBeforeWrites);
    }

    [Fact]
    public void ProductionConfirmationCanBeTurnedOffPerSession()
    {
        var s = new SessionDefinition { Environment = SessionEnvironment.Production, ConfirmOnProduction = false };
        Assert.False(s.AsksBeforeWrites);

        s.ConfirmChanges = true;
        Assert.True(s.AsksBeforeWrites);
    }

    [Fact]
    public void ReadOnlySessionNeverAsks()
    {
        var s = new SessionDefinition { Environment = SessionEnvironment.Production, ConfirmChanges = true, ReadOnly = true };
        Assert.False(s.AsksBeforeWrites);
    }

    [Fact]
    public void ConfirmChangesStillAsksOutsideProduction()
    {
        var s = new SessionDefinition { Environment = SessionEnvironment.Development, ConfirmChanges = true };
        Assert.True(s.AsksBeforeWrites);
    }

    [Fact]
    public void DefaultColoursAndOwnColourWins()
    {
        Assert.Null(new SessionDefinition().DisplayColor);
        Assert.Equal(0xC62828u, new SessionDefinition { Environment = SessionEnvironment.Production }.DisplayColor);
        Assert.Equal(0xEF6C00u, new SessionDefinition { Environment = SessionEnvironment.Staging }.DisplayColor);
        Assert.Equal(0x2E7D32u, new SessionDefinition { Environment = SessionEnvironment.Development }.DisplayColor);
        Assert.Equal(0x0000FFu, new SessionDefinition { Environment = SessionEnvironment.Production, Color = 0x0000FF }.DisplayColor);
    }

    [Fact]
    public void LabelsAreLowercaseAndNoneHasNone()
    {
        Assert.Null(SessionEnvironments.Label(SessionEnvironment.None));
        Assert.Equal("production", SessionEnvironments.Label(SessionEnvironment.Production));
        Assert.Equal("staging", SessionEnvironments.Label(SessionEnvironment.Staging));
        Assert.Equal("development", SessionEnvironments.Label(SessionEnvironment.Development));
    }

    [Fact]
    public void EnvironmentIsPartOfTheSettings()
    {
        var a = new SessionDefinition { Name = "x" };
        var b = a.Clone();
        Assert.True(a.HasSameSettings(b));

        b.Environment = SessionEnvironment.Production;
        Assert.False(a.HasSameSettings(b));
        a.CopySettingsFrom(b);
        Assert.Equal(SessionEnvironment.Production, a.Environment);

        b.ConfirmOnProduction = false;
        Assert.False(a.HasSameSettings(b));
        a.CopySettingsFrom(b);
        Assert.True(a.HasSameSettings(b));
    }
}
