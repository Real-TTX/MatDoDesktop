namespace MatDo.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The language of the program: <c>de</c>, <c>en</c> or null (the system decides). It takes effect at the next start (MatDesktop's MatLanguage).</summary>
    public string? Language { get; init; }

    /// <summary>The list the window shows (null: the first one).</summary>
    public Guid? CurrentLibraryId { get; init; }

    // ---- List ----

    /// <summary>Look for changes of other computers every so many seconds (their journals; a MatDo list asks its change feed every 30 s).</summary>
    public int WatchIntervalSeconds { get; init; } = 10;

    /// <summary>Show a notification at the time of a task with a time (the reminder).</summary>
    public bool NotifyReminders { get; init; } = true;

    /// <summary>The keys of the quick add from anywhere (a global hotkey, e.g. <c>Ctrl+Alt+A</c>; empty: none).</summary>
    public string QuickAddHotkey { get; init; } = "Ctrl+Alt+A";

    // ---- Updates ----

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    // ---- Remembered by the app ----

    /// <summary>This computer in the journals of the lists (made once, never changes).</summary>
    public Guid DeviceId { get; init; }

    /// <summary>Size of the main window (device-independent pixels).</summary>
    public double WindowWidth { get; init; } = 1320;

    public double WindowHeight { get; init; } = 860;

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    public bool FirstStartDone { get; init; }

    /// <summary>The calendar of a project shows a week (else a month): a choice of this computer, not of the list (the view of a project is the list's).</summary>
    public bool CalendarWeek { get; init; }

    /// <summary>Heute is shown as the timeline of the day (else as the list): a choice of this computer.</summary>
    public bool TodayTimeline { get; init; }

    /// <summary>How „Filter &amp; Labels“ shows all tasks (<see cref="ProjectViews"/>: list, board, calendar): a choice of this computer (a project keeps its own).</summary>
    public string AllTasksView { get; init; } = ProjectViews.List;

    public CloudSettings Cloud { get; init; } = new();
}

/// <summary>The connection to MatCloud. The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}
