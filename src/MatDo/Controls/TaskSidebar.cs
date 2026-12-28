using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDo.Core.Models;

namespace MatDo.Controls;

/// <summary>A project in the menu: its id, name, colour and the number of its open tasks.</summary>
internal sealed record ProjectEntry(string Id, string Name, string Color, int Count, bool IsFavorite);

/// <summary>
/// The menu of MatDo in MatDesktop's look (the items are MatNavItems), like the sidebar of MatBill: the views of the list (Eingang, Heute,
/// Demnächst, Filter &amp; Labels, Erledigt) with their counts, then the projects (favourites first, each with its colour dot and count; + makes one),
/// below the line Projekte verwalten, Listen and Einstellungen; at the foot the state, the version (About) and the fold to a rail.
/// </summary>
internal sealed class TaskSidebar : Border
{
    public const string InboxKey = "inbox";
    public const string TodayKey = "today";
    public const string UpcomingKey = "upcoming";
    public const string FiltersKey = "filters";
    public const string CompletedKey = "completed";
    public const string ProjectsKey = "projects";
    public const string LibrariesKey = "libraries";
    public const string SettingsKey = "settings";

    /// <summary>A project: <c>project:&lt;id&gt;</c>.</summary>
    public const string ProjectPrefix = "project:";

    private readonly Dictionary<string, MatNavItem> _items = [];
    private readonly Dictionary<string, TextBlock> _counts = [];
    private readonly Dictionary<string, Border> _dropMarks = [];
    private readonly ScrollViewer _scroll;
    private string? _drop;
    private readonly StackPanel _main = new() { Spacing = 2 };
    private readonly StackPanel _projects = new() { Spacing = 1 };
    private readonly StackPanel _bottom = new() { Spacing = 2 };
    private readonly Button _addProject = AddButton(T("Neues Projekt", "New project"));
    private readonly TextBlock _versionText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _version = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _updateText = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _update = new() { HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Button _fold = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _foot = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Control _projectsHeader;
    private IReadOnlyList<ProjectEntry> _projectList = [];
    private string? _current;
    private bool _isFolded;
    private double _windowWidth = 1280;
    private TopLevel? _topLevel;

    public TaskSidebar()
    {
        BorderThickness = new Thickness(0, 0, 1, 0);
        this.Use(BackgroundProperty, "Mat.NavBg");
        this.Use(BorderBrushProperty, "Mat.Border");
        var command = Ui.CommandKey.Name;
        _main.Children.Add(Counted(Item(InboxKey, "archive", T("Eingang", "Inbox"), $"{command}+1"), InboxKey));
        _main.Children.Add(Counted(Item(TodayKey, "calendar", T("Heute", "Today"), $"{command}+2"), TodayKey));
        _main.Children.Add(Item(UpcomingKey, "list", T("Demnächst", "Upcoming"), $"{command}+3"));
        _main.Children.Add(Item(FiltersKey, "filter", T("Filter & Labels", "Filters & labels"), $"{command}+4"));
        _main.Children.Add(Item(CompletedKey, "check-circle", T("Erledigt", "Completed"), $"{command}+5"));
        var title = new TextBlock { Text = T("Projekte", "Projects"), FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 4, 0, 4) }.Themed("MatText.Muted");
        _projectsHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title, Ui.Cell(_addProject, 0, 1) } };
        _addProject.Click += (_, _) => AddProjectRequested?.Invoke(this, EventArgs.Empty);
        _bottom.Children.Add(Item(ProjectsKey, "folder", T("Projekte verwalten", "Manage projects")));
        _bottom.Children.Add(Item(LibrariesKey, "database", T("Listen", "Lists")));
        _bottom.Children.Add(Line());
        _bottom.Children.Add(Item(SettingsKey, "settings", T("Einstellungen", "Settings"), $"{command}+,"));

        var scrolled = new StackPanel { Children = { _main, Line(), _projectsHeader, _projects } };
        var scroll = _scroll = new ScrollViewer { Content = scrolled, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, -8, 0), Padding = new Thickness(0, 0, 8, 0) };

        _version.Themed("MatButton.Link");
        _version.Content = _versionText;
        _version.Click += (_, _) => AboutRequested?.Invoke(this, EventArgs.Empty);
        _update.Themed("MatButton.Link");
        _update.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "download", Size = 16 }, _updateText } };
        _update.Click += (_, _) => UpdateRequested?.Invoke(this, EventArgs.Empty);
        _fold.Themed("MatButton.Icon");
        _fold.Click += (_, _) => IsFolded = !IsFolded;
        var versionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _version, Ui.Cell(_fold, 0, 1) } };
        var foot = new StackPanel { Children = { _bottom, _foot, _update, versionRow } };

        var dock = new DockPanel { Margin = new Thickness(12, 14, 12, 12) };
        dock.Children.Add(Ui.Docked(foot, Dock.Bottom));
        dock.Children.Add(scroll);
        Child = dock;
        AutomationProperties.SetName(this, T("Menü", "Menu"));
        Refresh();
    }

    /// <summary>An item was chosen: its key (<see cref="InboxKey"/> …, <c>project:&lt;id&gt;</c>).</summary>
    public event EventHandler<string>? Navigate;

    public event EventHandler? AboutRequested;

    public event EventHandler? UpdateRequested;

    public event EventHandler? AddProjectRequested;

    public event EventHandler<bool>? FoldChanged;

    public MatTitleBar? TitleBar { get; set; }

    public string Version { get; set; } = "0.0.0";

    public string Channel { get; set; } = MatVersion.Release;

    public string FoldShortcut { get; set; } = "";

    public Button VersionButton => _version;

    public Button FoldButton => _fold;

    public Button AddProjectButton => _addProject;

    /// <summary>The state of the list and the cloud above the version.</summary>
    public Control? Foot
    {
        get => _foot.Content as Control;
        set => _foot.Content = value;
    }

    /// <summary>The version of an update that waits (a link above the version), or null.</summary>
    public string? UpdateVersion
    {
        get => _update.IsVisible ? _updateText.Text : null;
        set
        {
            _update.IsVisible = value is not null;
            _updateText.Text = value is null ? "" : F("Update auf {0}", "Update to {0}", value);
            Refresh();
        }
    }

    public bool IsFolded
    {
        get => _isFolded;
        set
        {
            if (_isFolded == value)
            {
                return;
            }

            _isFolded = value;
            Refresh();
            ApplyWindowWidth(_windowWidth);
            FoldChanged?.Invoke(this, value);
        }
    }

    /// <summary>The key of the item shown now (its item has the accent tint), or null.</summary>
    public string? Current
    {
        get => _current;
        set
        {
            _current = value;
            foreach (var (key, item) in _items)
            {
                item.IsCurrent = key == value;
            }
        }
    }

    public MatNavItem? ItemOf(string key) => _items.GetValueOrDefault(key);

    /// <summary>The number shown beside an item (null for none).</summary>
    public string? CountOf(string key) => _counts.TryGetValue(key, out var count) && count.IsVisible ? count.Text : null;

    public static string ProjectKey(string id) => ProjectPrefix + id;

    public static string? ProjectIdOf(string? key) => key?.StartsWith(ProjectPrefix, StringComparison.Ordinal) == true ? key[ProjectPrefix.Length..] : null;

    /// <summary>The counts of the views and the projects of the open list.</summary>
    public void Show(int inbox, int today, IReadOnlyList<ProjectEntry> projects)
    {
        SetCount(InboxKey, inbox);
        SetCount(TodayKey, today);
        if (!projects.SequenceEqual(_projectList))
        {
            _projectList = projects;
            BuildProjects();
        }
    }

    public void ApplyWindowWidth(double windowWidth)
    {
        _windowWidth = windowWidth;
        Width = MatNav.WidthFor(_isFolded, windowWidth);
        if (TitleBar is not null)
        {
            TitleBar.BrandWidth = Width;
            TitleBar.IsNameVisible = !_isFolded || OperatingSystem.IsMacOS();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.SizeChanged += OnTopLevelSizeChanged;
            ApplyWindowWidth(_topLevel.ClientSize.Width > 0 ? _topLevel.ClientSize.Width : _windowWidth);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.SizeChanged -= OnTopLevelSizeChanged;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>The item a dragged task could go onto at <paramref name="point"/> (in this control): Eingang, Heute or a project – or null.</summary>
    public string? DropKeyAt(Point point)
    {
        if (!IsEffectivelyVisible || _scroll.TranslatePoint(default, this) is not { } scrollOrigin || !new Rect(scrollOrigin, _scroll.Bounds.Size).Contains(point))
        {
            return null;
        }

        foreach (var key in _dropMarks.Keys)
        {
            if (_items.GetValueOrDefault(key) is { IsEffectivelyVisible: true } item && item.TranslatePoint(default, this) is { } origin
                && new Rect(origin, item.Bounds.Size).Contains(point))
            {
                return key;
            }
        }

        return null;
    }

    /// <summary>Marks the item a dragged task is over (null: none).</summary>
    public void ShowDrop(string? key)
    {
        if (_drop == key)
        {
            return;
        }

        _drop = key;
        foreach (var (itemKey, mark) in _dropMarks)
        {
            mark.IsVisible = itemKey == key;
        }
    }

    /// <summary>The item marked as the target of a drag now (for the tests).</summary>
    public string? DropShown => _drop;

    private void OnTopLevelSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyWindowWidth(e.NewSize.Width);

    private void BuildProjects()
    {
        foreach (var key in _items.Keys.Where(key => key.StartsWith(ProjectPrefix, StringComparison.Ordinal)).ToList())
        {
            _items.Remove(key);
            _counts.Remove(key);
            _dropMarks.Remove(key);
        }

        _projects.Children.Clear();
        foreach (var project in _projectList)
        {
            var key = ProjectKey(project.Id);
            var item = Item(key, project.IsFavorite ? "star" : "circle", project.Name);
            item.Tag = project.Color;

            // the colour of the project as a dot over the place of the icon (a favourite keeps its star)
            var dot = TaskCells.Dot(project.Color, 10);
            dot.HorizontalAlignment = HorizontalAlignment.Left;
            dot.IsHitTestVisible = false;
            dot.Margin = new Thickness(17, 0, 0, 0);
            dot.IsVisible = !project.IsFavorite;
            if (project.IsFavorite)
            {
                item.Foreground = TaskCells.DataBrush(project.Color);
            }

            var counted = Counted(item, key);
            SetCount(key, project.Count);
            _projects.Children.Add(new Panel { Children = { counted, dot } });
        }

        _projectsHeader.IsVisible = !_isFolded;
        Refresh();
    }

    private Control Counted(MatNavItem item, string key)
    {
        var count = new TextBlock
        {
            FontSize = MatTokens.Type.FsXs,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            IsHitTestVisible = false,
            IsVisible = false,
        }.Themed("MatText.Muted");
        _counts[key] = count;

        // the mark of a drop target (TaskDrag): an outline in the accent behind the item, apart from the tint of the current page
        var mark = new Border { IsHitTestVisible = false, IsVisible = false, CornerRadius = new CornerRadius(MatTokens.Size.Radius), BorderThickness = new Thickness(1.5) };
        mark.Use(BackgroundProperty, "Mat.AccentSoft");
        mark.Use(BorderBrushProperty, "Mat.Accent");
        _dropMarks[key] = mark;
        return new Panel { Children = { mark, item, count } };
    }

    private void SetCount(string key, int count)
    {
        if (_counts.TryGetValue(key, out var text))
        {
            text.Text = count.ToString(CultureInfo.InvariantCulture);
            text.IsVisible = count > 0 && !_isFolded;
        }
    }

    private MatNavItem Item(string key, string icon, string label, string? shortcut = null)
    {
        var item = new MatNavItem(icon, label, shortcut) { IsCurrent = key == _current, IsFolded = _isFolded };
        item.Click += (_, _) =>
        {
            Current = key;
            Navigate?.Invoke(this, key);
        };
        _items[key] = item;
        return item;
    }

    private void Refresh()
    {
        foreach (var item in _items.Values)
        {
            item.IsFolded = _isFolded;
        }

        foreach (var (_, count) in _counts)
        {
            count.IsVisible = !_isFolded && count.Text is { Length: > 0 } text && text != "0";
        }

        _projectsHeader.IsVisible = !_isFolded;
        _versionText.Text = _isFolded ? Version.Split('-')[0] : MatVersion.Format(Version, Channel);
        ToolTip.SetTip(_version, MatVersion.Format(Version, Channel));
        _update.IsVisible = _updateText.Text is { Length: > 0 };
        _fold.Content = new MatIcon { Icon = "sidebar", Size = 18 };
        ToolTip.SetTip(_fold, _isFolded ? F("Menü öffnen ({0})", "Open menu ({0})", FoldShortcut) : F("Menü einklappen ({0})", "Collapse menu ({0})", FoldShortcut));
        AutomationProperties.SetName(_fold, _isFolded ? T("Menü öffnen", "Open menu") : T("Menü einklappen", "Collapse menu"));
        Grid.SetColumn(_fold, _isFolded ? 0 : 1);
        _version.IsVisible = !_isFolded;
    }

    private static Button AddButton(string name)
    {
        var button = new Button { Content = new MatIcon { Icon = "plus", Size = 16 }, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static Border Line() => new Border { Height = 1, Margin = new Thickness(12, 8, 12, 8) }.Use(Border.BackgroundProperty, "Mat.Border");
}
