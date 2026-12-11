using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixDo.Controls;
using ThixDo.Core.Business;
using ThixDo.Core.Infrastructure;
using ThixDo.Core.Models;

namespace ThixDo.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the
/// order of every Mat tray – "ThixDo 1.0.0", the state in words, "ThixDo öffnen", ThixDo's own items (Neue Aufgabe, Heute with its count, the lists
/// to switch to, Neu einlesen), "Einstellungen …", "Log-Ordner öffnen", "Update installieren …" while one waits, "Beenden". The state is the
/// dot of the icon: ready green, reading the list in the accent, a list that cannot be reached amber.
/// Windows: a left click opens the window, the right button the menu; macOS: every click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int LibrariesInMenu = 8;

    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private bool _updateAvailable;
    private bool _refreshPosted;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.DisplayName, AppInfo.Version, () => _app.ExitApplication())
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () => Ui.OpenExternal(AppPaths.LogDirectory),
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        SettingsService.Changed += OnChanged;
        LibraryService.StatusChanged += OnChanged;
        LibraryService.ListChanged += OnChanged;
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: ready, reading the library (a state of ThixDo's own, TRAY-02) or a library that cannot be reached.</summary>
    public static MatState State
    {
        get
        {
            var status = LibraryService.Status;
            return status.State switch
            {
                LibraryState.Scanning or LibraryState.Opening => MatState.Custom(status.Message, "--mat-accent", MatStateMark.Dot),
                LibraryState.Offline => MatState.Custom(status.Message, "--mat-warning", MatStateMark.Ring),
                _ => MatState.Running,
            };
        }
    }

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://ThixDo/Assets/tray-macos.png" : "avares://ThixDo/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of ThixDo's own (TRAY-04: only for what the user did not cause); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    public void Dispose()
    {
        SettingsService.Changed -= OnChanged;
        LibraryService.StatusChanged -= OnChanged;
        LibraryService.ListChanged -= OnChanged;
        _tray.Dispose();
    }

    /// <summary>Something changed: the menu, the tooltip and (only when the state looks different) the icon follow; coalesced.</summary>
    private void OnChanged(object? sender, object? e)
    {
        if (_refreshPosted)
        {
            return;
        }

        _refreshPosted = true;
        Ui.Post(() =>
        {
            _refreshPosted = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        Update();
        _tray.Refresh();
    }

    /// <summary>The model: the state, ThixDo's own items and whether an update waits.</summary>
    private void Update()
    {
        var status = LibraryService.Status;
        _menu.State = State;
        _menu.TooltipText = LibraryService.Current is { } current ? $"{current.Name} – {status.Message}" : "Aufgaben";
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();
        _menu.AddOwn("Neue Aufgabe …", () => _app.ShowQuickAdd(), enabled: LibraryService.CanWrite);
        var today = TaskService.CountToday();
        _menu.AddOwn(today == 0 ? "Heute: nichts offen" : $"Heute ({today}) …", () => _app.ShowMainWindow(window => window.ShowToday()));
        _menu.AddOwnSeparator();

        var libraries = LibraryService.List().OrderBy(library => library.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _menu.AddOwn("Liste", null, enabled: false);
        if (libraries.Count == 0)
        {
            _menu.AddOwn("   Noch keine Liste", null, enabled: false);
        }

        foreach (var library in libraries.Take(LibrariesInMenu))
        {
            var id = library.Id;
            var mark = LibraryService.Current?.Id == id ? "✓ " : "   ";
            _menu.AddOwn($"{mark}{MenuName(library.Name)}", () => _ = OpenAsync(id));
        }

        _menu.AddOwn("Neu einlesen", () => _ = ScanAsync(), enabled: status.State is LibraryState.Ready or LibraryState.Offline);
    }

    private async Task OpenAsync(Guid id)
    {
        if (_app.MainWindow is { } window)
        {
            await window.OpenLibraryAsync(id);
        }
        else
        {
            await LibraryService.OpenAsync(id);
        }

        Refresh();
    }

    private async Task ScanAsync()
    {
        try
        {
            await LibraryService.ScanAsync();
        }
        catch (BusinessException exception)
        {
            ShowNotification(AppInfo.DisplayName, exception.Message, isWarning: true);
        }
    }

    private static string MenuName(string name) => name.Length <= 36 ? name : name[..35] + "…";
}
