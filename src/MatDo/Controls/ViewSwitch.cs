using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using MatDo.Core.Models;

namespace MatDo.Controls;

/// <summary>The switch Liste | Kanban | Kalender in the head of a page: a project (its own view) and Filter &amp; Labels (this computer's).</summary>
internal sealed class ViewSwitch : StackPanel
{
    private readonly ToggleButton _list = Toggle("list", T("Liste", "List"));
    private readonly ToggleButton _board = Toggle("columns", T("Kanban", "Board"));
    private readonly ToggleButton _calendar = Toggle("calendar", T("Kalender", "Calendar"));

    public ViewSwitch(string name)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 2;
        Margin = new Avalonia.Thickness(0, 0, 8, 0);
        AutomationProperties.SetName(this, name);
        foreach (var (button, view) in new[] { (_list, ProjectViews.List), (_board, ProjectViews.Board), (_calendar, ProjectViews.Calendar) })
        {
            Children.Add(button);
            button.Click += (_, _) => Chosen?.Invoke(this, view);
        }
    }

    public event EventHandler<string>? Chosen;

    /// <summary>The view that is marked.</summary>
    public string View
    {
        set
        {
            _list.IsChecked = value == ProjectViews.List;
            _board.IsChecked = value == ProjectViews.Board;
            _calendar.IsChecked = value == ProjectViews.Calendar;
        }
    }

    public ToggleButton ButtonOf(string view) => view switch { ProjectViews.Board => _board, ProjectViews.Calendar => _calendar, _ => _list };

    internal static ToggleButton Toggle(string icon, string text)
    {
        var toggle = new ToggleButton
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new MatIcon { Icon = icon, Size = 16 }, new TextBlock { Text = text } } },
        };
        AutomationProperties.SetName(toggle, text);
        return toggle;
    }
}
