using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDo.Controls;
using MatDo.Core.Business;

namespace MatDo.Dialogs;

/// <summary>
/// The quick add from anywhere (the global shortcut, the tray, the menu bar): a small window in front of every other with the quick add box of the open list
/// – marks and chips like on the pages, the task goes into the inbox unless the text names a project. Enter adds and closes, Shift+Enter adds and stays
/// open for the next one, Esc closes.
/// </summary>
internal sealed class QuickAddWindow : MatWindow
{
    private readonly QuickAddBox _box = new();
    private readonly InfoBar _message = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _list = new() { VerticalAlignment = VerticalAlignment.Center };
    private bool _stayOpen;

    private QuickAddWindow()
    {
        Title = T("Neue Aufgabe", "New task");
        Width = 640;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Use(BackgroundProperty, "Mat.Surface");
        _list.Themed("MatText.Muted");
        _box.Message = _message;
        _box.Added += (_, task) =>
        {
            Added = task.Content;
            if (_stayOpen)
            {
                _message.Show(F("„{0}“ ist hinzugefügt.", "“{0}” is added.", task.Content), InfoSeverity.Success);
                _box.FocusBox();
            }
            else
            {
                Close();
            }
        };
        _box.Box.AddHandler(KeyDownEvent, (_, e) =>
        {
            _stayOpen = e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (e.Key == Key.Escape && (_box.Box.Text ?? "").Length == 0)
            {
                e.Handled = true;
                Close();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var heading = new TextBlock { Text = T("Neue Aufgabe", "New task"), FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { Ui.Docked(_list, Dock.Right), heading } };
        Content = new StackPanel { Margin = new Thickness(22, 18), Children = { head, _box, _message } };
        Opened += (_, _) =>
        {
            Current = this;
            _box.FocusBox();
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The window shown now (one at a time).</summary>
    internal static QuickAddWindow? Current { get; private set; }

    /// <summary>The title of the last task added (tests).</summary>
    internal string? Added { get; private set; }

    internal QuickAddBox Box => _box;

    /// <summary>Opens the quick add (or brings the open one to the front).</summary>
    public static QuickAddWindow Open()
    {
        if (Current is { } open)
        {
            open.Activate();
            open._box.FocusBox();
            return open;
        }

        var window = new QuickAddWindow();
        window._list.Text = LibraryService.Current is { } list ? F("in „{0}“", "in “{0}”", list.Name) : T("Keine Liste geöffnet", "No list open");
        window._box.IsEnabled = LibraryService.CanWrite;
        if (!LibraryService.CanWrite)
        {
            window._message.Show(LibraryService.ReadOnlyReason ?? T("Öffne zuerst eine Liste.", "Open a list first."), InfoSeverity.Warning);
        }

        window.Show();
        window.Activate();
        return window;
    }
}
