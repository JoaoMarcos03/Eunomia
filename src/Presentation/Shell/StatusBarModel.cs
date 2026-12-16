using System.Globalization;

namespace Eunomia.Presentation.Shell;

/// <summary>
/// The 7 status bar panels (section 5.3, appendix C §1.6, FAM-L06): 0 info, 1 position <c>r:c (sel)</c>,
/// 2 "Connected: …", 3 server type and version, 4 "Uptime: …", 5 "Server time: …" with a progress bar on
/// top, 6 "Idle." or the message of the operation in progress.
/// </summary>
public sealed class StatusBarModel : ObservableObject
{
    public const string IdleText = "Idle.";

    private string _info = string.Empty;
    private string _position = string.Empty;
    private string _connected = "Disconnected.";
    private string _server = string.Empty;
    private string _uptime = string.Empty;
    private string _serverTime = string.Empty;
    private string _busy = IdleText;
    private double? _progress;
    private string? _serverTooltip;
    private string _transaction = string.Empty;
    private string _aggregates = string.Empty;

    public string Info { get => _info; set => Set(ref _info, value); }

    public string Position { get => _position; set => Set(ref _position, value); }

    /// <summary>
    /// Aggregates of the selected grid cells (roadmap Q.5): "Count: 5   Sum: 15 …", shown on the right of panel 0; empty
    /// with fewer than 2 selected rows. A click copies them.
    /// </summary>
    public string Aggregates { get => _aggregates; set => Set(ref _aggregates, value); }

    public string Connected { get => _connected; set => Set(ref _connected, value); }

    /// <summary>
    /// Transaction state of the active session (section 14.5): empty, "Transaction open" or "Uncommitted changes"; when it
    /// is not empty, panel 2 shows it instead of the connection time, with a warning background.
    /// </summary>
    public string Transaction { get => _transaction; set => Set(ref _transaction, value); }

    public bool HasUncommittedChanges => _transaction == "Uncommitted changes";

    public string Server { get => _server; set => Set(ref _server, value); }

    /// <summary>Panel 3 hover: key/value pairs of the connection.</summary>
    public string? ServerTooltip { get => _serverTooltip; set => Set(ref _serverTooltip, value); }

    public string Uptime { get => _uptime; set => Set(ref _uptime, value); }

    public string ServerTime { get => _serverTime; set => Set(ref _serverTime, value); }

    /// <summary>Panel 6; any text other than <see cref="IdleText"/> shows the hourglass.</summary>
    public string Busy { get => _busy; set => Set(ref _busy, value); }

    public bool IsBusy => !string.Equals(Busy, IdleText, StringComparison.Ordinal);

    /// <summary>Progress 0–1 drawn on top of panel 5; <c>null</c> hides the bar.</summary>
    public double? Progress { get => _progress; set => Set(ref _progress, value); }

    public void SetIdle()
    {
        Busy = IdleText;
        Progress = null;
    }

    public void ShowDisconnected()
    {
        Connected = "Disconnected.";
        Transaction = string.Empty;
        Server = string.Empty;
        ServerTooltip = null;
        Uptime = string.Empty;
        ServerTime = string.Empty;
    }

    public void ShowConnection(TimeSpan connectedFor, TimeSpan? serverUptime, DateTimeOffset? serverNow)
    {
        Connected = "Connected: " + DurationFormatter.Format(connectedFor);
        Uptime = "Uptime: " + (serverUptime is { } u ? DurationFormatter.Format(u) : "unknown");
        ServerTime = serverNow is { } t ? "Server time: " + t.ToString("t", CultureInfo.CurrentCulture) : string.Empty;
    }
}

/// <summary>
/// Durations as in HeidiSQL ("Connected: 4 days, 00:10 h", "Uptime: 10 days, 06:52 h"). Below one day it
/// also shows the seconds ("00:05:12 h").
/// </summary>
public static class DurationFormatter
{
    public static string Format(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }
        var days = (int)duration.TotalDays;
        return days switch
        {
            0 => string.Create(CultureInfo.InvariantCulture, $"{duration.Hours:00}:{duration.Minutes:00}:{duration.Seconds:00} h"),
            1 => string.Create(CultureInfo.InvariantCulture, $"1 day, {duration.Hours:00}:{duration.Minutes:00} h"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{days} days, {duration.Hours:00}:{duration.Minutes:00} h"),
        };
    }
}
