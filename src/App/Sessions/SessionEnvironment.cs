namespace Eunomia.App.Sessions;

/// <summary>
/// Environment tag of a saved session (roadmap Q.3): a colour on the session's tabs and tree node, and on Production a
/// confirmation before anything that writes. Saved by name; a file without the field reads as <see cref="None"/>.
/// </summary>
public enum SessionEnvironment
{
    None = 0,
    Development = 1,
    Staging = 2,
    Production = 3,
}

public static class SessionEnvironments
{
    /// <summary>Default colour (0xRRGGBB) of each tag; the session's own colour, when set, replaces it.</summary>
    public static uint? DefaultColor(SessionEnvironment environment) => environment switch
    {
        SessionEnvironment.Development => 0x2E7D32,
        SessionEnvironment.Staging => 0xEF6C00,
        SessionEnvironment.Production => 0xC62828,
        _ => null,
    };

    /// <summary>Short label shown next to the session name ("production"), or <c>null</c> for <see cref="SessionEnvironment.None"/>.</summary>
    public static string? Label(SessionEnvironment environment) => environment switch
    {
        SessionEnvironment.Development => "development",
        SessionEnvironment.Staging => "staging",
        SessionEnvironment.Production => "production",
        _ => null,
    };
}
