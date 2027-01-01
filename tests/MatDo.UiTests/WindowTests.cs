using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatDo.Controls;
using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Dialogs;
using MatDo.Pages;

namespace MatDo.UiTests;

/// <summary>
/// The main window as a person uses it: the first start, the quick add with its marks, a task edited on its page and checked off, the context menu, sub-tasks
/// that fold, projects with sections, labels, the filter, Erledigt, the quick add window, a read-only list, every page in light and dark, About, no colour of
/// its own. Every test ends with no exception a handler threw on the dispatcher.
/// </summary>
public sealed class WindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_first_start_invites_to_create_a_list_and_the_form_shows_errors_at_their_field()
    {
        var window = await TestData.WindowAsync();
        Assert.IsType<TaskViewPage>(window.CurrentPage);
        Assert.True(Shows(window, "Noch keine Liste"));

        window.ShowLibraryForm(null);
        await TestData.SettleAsync();
        window.LibraryForm.KindCards.SelectedKey = "folder";
        Click(window.LibraryForm.SaveButton);
        await TestData.SettleAsync();
        Assert.Empty(LibraryService.List());

        _data.PickedFolder = Path.Combine(_data.Folder, "Privat");
        Directory.CreateDirectory(_data.PickedFolder);
        window.LibraryForm.NameBox.Text = "Privat";
        window.LibraryForm.Tabs.SelectedIndex = 1;
        window.LibraryForm.FolderBox.Text = _data.PickedFolder;
        Click(window.LibraryForm.SaveButton);
        await TestData.UntilAsync(() => LibraryService.Current?.Name == "Privat", "the new list is open");
        await TestData.UntilAsync(() => ProjectService.Inbox() is not null, "the inbox is made");
        Assert.True(File.Exists(LibraryLayout.ManifestFile(_data.PickedFolder)));
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_quick_add_marks_what_it_reads_and_adds_the_task_where_the_page_stands()
    {
        await _data.OpenEmptyAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus", Color = "#299438" }, null);
        var window = await TestData.WindowAsync();
        window.ShowProject(haus.Id);
        await TestData.SettleAsync();
        var quick = window.TasksPage.QuickAdd;
        Assert.Equal(haus.Id, quick.Defaults.ProjectId);

        quick.Box.Text = "Rasen mähen morgen 17 Uhr @draußen p2";
        await quick.RefreshMarksAsync();
        Assert.Contains(quick.Marks, mark => mark.Kind == TokenKind.Date);
        Assert.Contains(quick.Marks, mark => mark.Kind == TokenKind.Label);
        Assert.Contains(quick.Marks, mark => mark.Kind == TokenKind.Priority);
        Assert.Contains("P2", quick.ChipTexts);
        Assert.Contains("draußen", quick.ChipTexts);
        Assert.NotNull(window.CaptureRenderedFrame());

        quick.Box.Focus();
        Press(quick.Box, Key.Enter);
        await TestData.UntilAsync(() => TaskService.All().Count == 1 && quick.Box.Text == "", "the task is added and the box empty");
        var task = TaskService.All()[0];
        Assert.Equal("Rasen mähen", task.Content);
        Assert.Equal(haus.Id, task.ProjectId);
        Assert.Equal(AppClock.Today.AddDays(1), task.DueDate);
        Assert.Equal(2, task.Priority);
        Assert.Equal("", quick.Box.Text);
        await TestData.UntilAsync(() => window.TasksPage.List.Rows.Count == 1, "the project shows it");

        // Heute: the day is the default, the text wins
        window.ShowToday();
        await TestData.SettleAsync();
        window.TasksPage.QuickAdd.Box.Text = "Milch kaufen";
        await window.TasksPage.QuickAdd.AddAsync();
        Assert.Equal(AppClock.Today, TaskService.All().Single(item => item.Content == "Milch kaufen").DueDate);
        Assert.Equal(ProjectService.Inbox()!.Id, TaskService.All().Single(item => item.Content == "Milch kaufen").ProjectId);
        await TestData.UntilAsync(() => window.TasksPage.List.Rows.Any(row => row.Task.Content == "Milch kaufen"), "Heute shows it");
        await TestData.UntilAsync(() => window.Menu.CountOf(TaskSidebar.TodayKey) == "1", "the menu counts it", () => window.Menu.CountOf(TaskSidebar.TodayKey) ?? "none");
        Close(window);
    }

    [AvaloniaFact]
    public async Task A_task_is_edited_on_its_page_commented_and_checked_off()
    {
        await _data.OpenEmptyAsync();
        var label = await LabelService.SaveAsync(LabelService.New() with { Name = "wichtig", Color = "#d03d33" }, null);
        var task = await TaskService.SaveAsync(TaskService.New() with { Content = "Angebot schreiben", DueDate = AppClock.Today }, null);
        var window = await TestData.WindowAsync();
        window.ShowToday();
        await TestData.SettleAsync();
        var row = window.TasksPage.List.RowOf(task.Id)!;
        row.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
        await TestData.SettleAsync();
        var form = Assert.IsType<TaskForm>(window.CurrentPage);
        Assert.Equal("Angebot schreiben", form.ContentBox.Text);

        // empty title: the message at its field
        form.ContentBox.Text = " ";
        Click(form.SaveButton);
        await TestData.SettleAsync();
        Assert.Same(form, window.CurrentPage);
        Assert.Equal("Angebot schreiben", TaskService.Find(task.Id)!.Content);

        form.ContentBox.Text = "Angebot für Becker";
        form.DescriptionBox.Text = "Preise vom letzten Jahr";
        form.PriorityBox.SelectedIndex = 0;
        form.Due.TimeBox.Text = "14:30";
        form.Due.RepeatBox.SelectedIndex = 1; // jeden Tag
        form.GetVisualDescendants().OfType<CheckBox>().Single(box => (string?)box.Tag == label.Id).IsChecked = true;
        Assert.Contains("14:30", form.Due.Summary, StringComparison.Ordinal);
        Click(form.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is TaskViewPage, "back on Heute");
        var saved = TaskService.Find(task.Id)!;
        Assert.Equal(("Angebot für Becker", 1, "d:1", new TimeOnly(14, 30)), (saved.Content, saved.Priority, saved.Recurrence, saved.DueTime!.Value));
        Assert.Equal([label.Id], saved.Labels);
        Assert.Equal("Preise vom letzten Jahr", saved.Description);

        // a comment, then the check-off: a daily task moves on and stays open
        window.ShowTaskForm(task.Id);
        await TestData.SettleAsync();
        form.Tabs.SelectedIndex = 2;
        form.CommentBox.Text = "Bis Freitag";
        Click(form.AddCommentButton);
        await TestData.UntilAsync(() => TaskService.Find(task.Id)!.Comments.Count == 1, "the comment is saved");
        Click(form.CompleteButton);
        await TestData.UntilAsync(() => TaskService.Find(task.Id)!.DueDate == AppClock.Today.AddDays(1), "the task moved to tomorrow");
        Assert.False(TaskService.Find(task.Id)!.IsCompleted);
        Assert.Single(TaskService.Completed());

        // the check circle of a plain task completes it
        var plain = await TaskService.SaveAsync(TaskService.New() with { Content = "Brot", DueDate = AppClock.Today }, null);
        window.ShowToday();
        await TestData.UntilAsync(() => window.TasksPage.List.CheckOf(plain.Id) is not null, "Brot is shown");
        Click(window.TasksPage.List.CheckOf(plain.Id)!);
        await TestData.UntilAsync(() => TaskService.Find(plain.Id)!.IsCompleted, "Brot is done");
        await TestData.UntilAsync(() => window.TasksPage.List.CheckOf(plain.Id) is null, "Brot left Heute");
        Close(window);
    }

    [AvaloniaFact]
    public async Task Sub_tasks_fold_and_a_project_has_its_sections()
    {
        await _data.OpenEmptyAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        haus = await ProjectService.AddSectionAsync(haus, "Garten");
        var parent = await TaskService.SaveAsync(TaskService.New() with { Content = "Hochbeet", ProjectId = haus.Id }, null);
        var child = await TaskService.SaveAsync(TaskService.New() with { Content = "Holz bestellen", ParentId = parent.Id }, null);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Rasen", ProjectId = haus.Id, SectionId = haus.Sections[0].Id }, null);
        var window = await TestData.WindowAsync();
        window.ShowProject(haus.Id);
        await TestData.SettleAsync();
        var list = window.TasksPage.List;
        Assert.Equal(["Hochbeet", "Holz bestellen", "Rasen"], list.Rows.Select(row => row.Task.Content));
        Assert.Contains("Garten", list.Headings);
        list.ToggleFold(parent.Id);
        await TestData.SettleAsync();
        Assert.Equal(["Hochbeet", "Rasen"], list.Rows.Select(row => row.Task.Content));
        Assert.False(list.RowOf(child.Id)!.IsVisible);
        list.ToggleFold(parent.Id);

        // reorder with the keys (as a drag does): Rasen moves into no other section, Hochbeet stays above
        var second = await TaskService.SaveAsync(TaskService.New() with { Content = "Zaun", ProjectId = haus.Id }, null);
        window.ShowProject(haus.Id);
        await TestData.SettleAsync();
        await window.TasksPage.List.MoveAsync(second.Id, -1);
        await TestData.SettleAsync();
        Assert.Equal(["Zaun", "Hochbeet", "Holz bestellen", "Rasen"], window.TasksPage.List.Rows.Select(row => row.Task.Content));
        Close(window);
    }

    [AvaloniaFact]
    public async Task Filter_shows_all_tasks_as_a_board_of_projects_and_as_a_calendar()
    {
        await _data.OpenEmptyAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        var garten = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Garten" }, null);
        var zaun = await TaskService.SaveAsync(TaskService.New() with { Content = "Zaun", ProjectId = haus.Id }, null);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Rasen", ProjectId = garten.Id, DueDate = AppClock.Today }, null);
        var lang = await TaskService.SaveAsync(TaskService.New() with { Content = "Rückmeldung von Jana zum Angebot für den neuen Zaun einholen", DueDate = AppClock.Today, Priority = 4 }, null);
        var window = await TestData.WindowAsync();
        window.ShowFilters();
        await TestData.SettleAsync();
        var page = window.FiltersPage;
        Assert.Same(page.List, page.Body);

        page.SetView(ProjectViews.Board);
        await TestData.SettleAsync();
        var board = page.Board;
        Assert.Same(board, page.Body);
        Assert.True(page.Views.ButtonOf(ProjectViews.Board).IsChecked);
        Assert.Equal(["Eingang", "Garten", "Haus"], board.ColumnNames.Order());

        // the mouse: a card dropped on another column moves to that project
        var start = board.CardOf(zaun.Id)!.TranslatePoint(new Avalonia.Point(60, 12), window)!.Value;
        var end = board.AddButtonOf("Garten")!.TranslatePoint(new Avalonia.Point(20, 4), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Avalonia.Point(start.X + 20, start.Y + 20));
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(garten.Id, TaskService.Find(zaun.Id)!.ProjectId);
        Assert.Equal(["Rasen", "Zaun"], board.CardsOf("Garten").Order());

        // the calendar: every project's tasks; the choice stays for the next visit
        page.SetView(ProjectViews.Calendar);
        await TestData.SettleAsync();
        Assert.Same(page.Calendar, page.Body);
        Assert.Contains("Rasen", page.Calendar.TasksOn(AppClock.Today));
        Assert.Contains("Zaun", page.Calendar.Undated);
        Assert.Equal(ProjectViews.Calendar, SettingsService.Get().AllTasksView);

        // a long title ends inside its day
        page.Calendar.SetWeek(false);
        await TestData.SettleAsync();
        var chip = page.Calendar.ChipOf(lang.Id, AppClock.Today)!;
        var title = chip.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == lang.Content);
        Assert.True(title.TranslatePoint(new Avalonia.Point(title.Bounds.Width, 0), chip)!.Value.X <= chip.Bounds.Width, "the title runs out of its day");
        page.SetView(ProjectViews.List);
        Close(window);
    }

    [AvaloniaFact]
    public async Task A_project_is_shown_as_a_board_or_a_calendar_and_moving_a_card_or_a_task_changes_its_section_or_day()
    {
        await _data.OpenEmptyAsync();
        AppClock.Pin(new DateTimeOffset(2026, 12, 9, 8, 15, 0, TimeSpan.FromHours(1))); // a week later is in the same month
        var today = AppClock.Today;
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        haus = await ProjectService.AddSectionAsync(haus, "Planung");
        haus = await ProjectService.AddSectionAsync(haus, "Erledigen");
        var (planung, erledigen) = (haus.Sections[0].Id, haus.Sections[1].Id);
        var hecke = await TaskService.SaveAsync(TaskService.New() with { Content = "Hecke", ProjectId = haus.Id, SectionId = planung }, null);
        var zaun = await TaskService.SaveAsync(TaskService.New() with { Content = "Zaun", ProjectId = haus.Id, Priority = 1 }, null);
        var rasen = await TaskService.SaveAsync(TaskService.New() with { Content = "Rasen", ProjectId = haus.Id, SectionId = erledigen, DueDate = today, DueTime = new TimeOnly(17, 0), Recurrence = "w:1" }, null);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Fenster", ProjectId = haus.Id }, null);
        var window = await TestData.WindowAsync();
        window.ShowProject(haus.Id);
        await TestData.SettleAsync();
        var page = window.TasksPage;
        Assert.Equal(ProjectViews.List, page.ShownView);
        Assert.True(page.ViewButton(ProjectViews.List).IsChecked);

        // the board: kept with the project
        await page.SetViewAsync(ProjectViews.Board);
        await TestData.SettleAsync();
        Assert.Equal(ProjectViews.Board, ProjectService.Find(haus.Id)!.View);
        Assert.Equal(ProjectViews.Board, page.ShownView);
        Assert.True(page.ViewButton(ProjectViews.Board).IsChecked);
        var board = page.Board;
        Assert.Equal([TaskBoard.NoSection, "Planung", "Erledigen"], board.ColumnNames);
        Assert.Equal(["Zaun", "Fenster"], board.CardsOf(TaskBoard.NoSection));
        Assert.True(Shows(board, "P1"));

        // the keyboard: Alt+→ moves Zaun into Planung
        Press(board.CardOf(zaun.Id)!, Key.Right, KeyModifiers.Alt);
        await TestData.SettleAsync();
        Assert.Equal(planung, TaskService.Find(zaun.Id)!.SectionId);
        Assert.Contains("Zaun", board.CardsOf("Planung"));

        // the mouse: Hecke dragged onto Erledigen, under Rasen
        var from = board.CardOf(hecke.Id)!;
        var to = board.AddButtonOf("Erledigen")!;
        var start = from.TranslatePoint(new Avalonia.Point(40, 12), window)!.Value;
        var end = to.TranslatePoint(new Avalonia.Point(20, 4), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Avalonia.Point(start.X + 20, start.Y + 20));
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(erledigen, TaskService.Find(hecke.Id)!.SectionId);
        Assert.Equal(["Rasen", "Hecke"], board.CardsOf("Erledigen"));

        // the calendar: the tasks on their days, the later dates of Rasen, the strip without a date
        await page.SetViewAsync(ProjectViews.Calendar);
        await TestData.SettleAsync();
        var calendar = page.Calendar;
        calendar.SetWeek(false);
        await TestData.SettleAsync();
        Assert.Equal(ProjectViews.Calendar, page.ShownView);
        Assert.Contains("Rasen", calendar.TasksOn(today));
        Assert.Contains("↻ Rasen", calendar.TasksOn(today.AddDays(7)));
        Assert.Contains("Fenster", calendar.Undated);

        // Alt+→: a day later, time and repetition stay
        Press(calendar.ChipOf(rasen.Id, today)!, Key.Right, KeyModifiers.Alt);
        await TestData.SettleAsync();
        var moved = TaskService.Find(rasen.Id)!;
        Assert.Equal(today.AddDays(1), moved.DueDate);
        Assert.Equal(new TimeOnly(17, 0), moved.DueTime);
        Assert.Equal("w:1", moved.Recurrence);

        // a drag onto a day gives Fenster that day (in the week: the strip and the days on the screen)
        calendar.SetWeek(true);
        await TestData.SettleAsync();
        var fenster = TaskService.All().First(task => task.Content == "Fenster");
        var chip = calendar.ChipOf(fenster.Id, null)!;
        var monday = ProjectCalendar.MondayOf(today);
        var day = monday == today ? today.AddDays(1) : monday;
        var chipPoint = chip.TranslatePoint(new Avalonia.Point(30, 8), window)!.Value;
        var dayPoint = calendar.NumberOf(day)!.TranslatePoint(new Avalonia.Point(8, 8), window)!.Value;
        window.MouseDown(chipPoint, MouseButton.Left);
        window.MouseMove(new Avalonia.Point(chipPoint.X + 15, chipPoint.Y - 15));
        window.MouseMove(dayPoint);
        window.MouseUp(dayPoint, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(day, TaskService.Find(fenster.Id)!.DueDate);

        // a day's number opens the quick add with that day
        calendar.SetWeek(false);
        await TestData.SettleAsync();
        var number = calendar.NumberOf(today.AddDays(3))!;
        number.Flyout!.ShowAt(number);
        await TestData.SettleAsync();
        var box = number.Flyout is Flyout { Content: Panel panel } ? panel.Children.OfType<QuickAddBox>().Single() : throw new InvalidOperationException("no quick add");
        box.Box.Text = "Dachrinne reinigen";
        Assert.True(await box.AddAsync());
        await TestData.SettleAsync();
        var added = TaskService.All().Single(task => task.Content == "Dachrinne reinigen");
        Assert.Equal(today.AddDays(3), added.DueDate);
        Assert.Equal(haus.Id, added.ProjectId);
        Close(window);
    }

    [AvaloniaFact]
    public async Task Heute_as_the_timeline_takes_a_task_to_a_time_changes_its_length_and_gives_it_back()
    {
        await _data.OpenEmptyAsync();
        AppClock.Pin(new DateTimeOffset(AppClock.Today.ToDateTime(new TimeOnly(8, 15), DateTimeKind.Local)));
        var today = AppClock.Today;
        var bericht = await TaskService.SaveAsync(TaskService.New() with { Content = "Bericht", DueDate = today, DueTime = new TimeOnly(9, 0), DurationMinutes = 90 }, null);
        var anruf = await TaskService.SaveAsync(TaskService.New() with { Content = "Anruf", DueDate = today, DurationMinutes = 30 }, null);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Rechnung", DueDate = today.AddDays(-1) }, null);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Übermorgen", DueDate = today.AddDays(2) }, null);
        var rasen = await TaskService.SaveAsync(TaskService.New() with { Content = "Rasen", DueDate = today, DueTime = new TimeOnly(13, 0), Recurrence = "w:1" }, null);
        var window = await TestData.WindowAsync();
        window.ShowToday();
        await TestData.SettleAsync();
        var page = window.TasksPage;
        Assert.False(page.IsTimeline);
        page.SetTimeline(true);
        await TestData.SettleAsync();
        Assert.True(SettingsService.Get().TodayTimeline);
        var day = page.Day;
        Assert.Equal(["09:00–10:30 Bericht", "13:00 Rasen"], day.Timed);
        Assert.Equal(["Rechnung", "Anruf"], day.Untimed);
        Assert.Equal(["2 Std. 30 Min. frei"], day.Gaps.Select(gap => ((IconLabel)gap.Content!).Text));

        // in the hand over the day: its place and time are shown; Esc puts it back
        var start = day.CardOf(anruf.Id)!.TranslatePoint(new Point(70, 14), window)!.Value;
        Point At(int hour, int minute, double grip) => day.PointOf(new TimeOnly(hour, minute), window)!.Value + new Point(40, grip);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X + 20, start.Y + 10));
        window.MouseMove(At(11, 0, 12));
        Assert.Equal("11:00", TaskDrag.Current!.Hint);
        Assert.True(day.IsPlaceShown);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(day.IsPlaceShown);
        window.MouseUp(At(11, 0, 12), MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Null(TaskService.Find(anruf.Id)!.DueTime);

        // dropped: it has that time (taken at another place: a second press at the same one would be a double click)
        start = day.CardOf(anruf.Id)!.TranslatePoint(new Point(130, 14), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X + 20, start.Y + 10));
        window.MouseMove(At(11, 0, 12));
        window.MouseUp(At(11, 0, 12), MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(new TimeOnly(11, 0), TaskService.Find(anruf.Id)!.DueTime);
        Assert.Equal(["09:00–10:30 Bericht", "11:00–11:30 Anruf", "13:00 Rasen"], day.Timed);

        // the repeating one moves only this once, held at the place it was taken
        start = day.CardOf(rasen.Id)!.TranslatePoint(new Point(70, 8), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X + 20, start.Y - 10));
        window.MouseMove(At(12, 0, 8));
        window.MouseUp(At(12, 0, 8), MouseButton.Left);
        await TestData.SettleAsync();
        var moved = TaskService.Find(rasen.Id)!;
        Assert.Equal((new TimeOnly(13, 0), new TimeOnly(12, 0)), (moved.DueTime, moved.Time));
        Assert.Contains("nur diesmal", page.Day.Message!.Text, StringComparison.Ordinal);

        // the lower edge: until 11:00
        var edge = day.EdgeOf(bericht.Id)!.TranslatePoint(new Point(200, 5), window)!.Value;
        window.MouseDown(edge, MouseButton.Left);
        window.MouseMove(new Point(edge.X, edge.Y + 6));
        window.MouseMove(new Point(edge.X, At(11, 0, 0).Y));
        window.MouseUp(new Point(edge.X, At(11, 0, 0).Y), MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(120, TaskService.Find(bericht.Id)!.DurationMinutes);

        // the keys: a quarter of an hour later, a quarter shorter, out of the day, into it at the next quarter from now
        Press(day.CardOf(bericht.Id)!, Key.Down, KeyModifiers.Alt);
        await TestData.SettleAsync();
        Press(day.CardOf(bericht.Id)!, Key.Up, KeyModifiers.Alt | KeyModifiers.Shift);
        await TestData.SettleAsync();
        Assert.Contains("09:15–11:00 Bericht", day.Timed);
        Press(day.CardOf(anruf.Id)!, Key.Left, KeyModifiers.Alt);
        await TestData.SettleAsync();
        Assert.Contains("Anruf", day.Untimed);
        Press(day.CardOf(anruf.Id)!, Key.Right, KeyModifiers.Alt);
        await TestData.SettleAsync();
        Assert.Contains("08:30–09:00 Anruf", day.Timed);

        // back to the left side: no time
        start = day.CardOf(anruf.Id)!.TranslatePoint(new Point(70, 8), window)!.Value;
        var left = day.CardOf(TaskService.All().Single(task => task.Content == "Rechnung").Id)!.TranslatePoint(new Point(40, 60), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X - 20, start.Y));
        window.MouseMove(left);
        Assert.Equal("Ohne Uhrzeit", TaskDrag.Current!.Hint);
        window.MouseUp(left, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Null(TaskService.Find(anruf.Id)!.DueTime);

        // free time: the quick add at its beginning
        var gap = day.Gaps.Single();
        Assert.Equal("Aufgabe um 11:00 hinzufügen", Avalonia.Automation.AutomationProperties.GetName(gap));
        gap.Flyout!.ShowAt(gap);
        await TestData.SettleAsync();
        var box = gap.Flyout is Flyout { Content: Panel panel } ? panel.Children.OfType<QuickAddBox>().Single() : throw new InvalidOperationException("no quick add");
        box.Box.Text = "Kaffee 15 Min.";
        Assert.True(await box.AddAsync());
        await TestData.SettleAsync();
        var coffee = TaskService.All().Single(task => task.Content == "Kaffee");
        Assert.Equal((today, new TimeOnly(11, 0), 15), (coffee.DueDate, coffee.DueTime, coffee.DurationMinutes));

        // the page of a task: how long it takes
        window.ShowTaskForm(rasen.Id);
        await TestData.SettleAsync();
        Assert.Contains("nur diesmal um 12:00", window.TaskForm.Due.Summary, StringComparison.Ordinal);
        window.TaskForm.Due.DurationBox.SelectedItem = window.TaskForm.Due.DurationBox.Items.OfType<ComboBoxItem>().Single(item => item.Content as string == "45 Min.");
        Click(window.TaskForm.SaveButton);
        await TestData.SettleAsync();
        moved = TaskService.Find(rasen.Id)!;
        Assert.Equal((45, new TimeOnly(12, 0)), (moved.DurationMinutes, moved.Time));

        // the list again
        window.ShowToday();
        page.SetTimeline(false);
        await TestData.SettleAsync();
        Assert.False(SettingsService.Get().TodayTimeline);
        Assert.True(page.List.IsEffectivelyVisible);
        AppClock.Pin(null);
        Close(window);
    }

    [AvaloniaFact]
    public async Task A_task_in_the_hand_follows_the_pointer_and_goes_onto_a_column_a_section_a_day_a_project_or_Heute()
    {
        await _data.OpenEmptyAsync();
        var today = AppClock.Today;
        var arbeit = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Arbeit" }, null);
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        haus = await ProjectService.AddSectionAsync(haus, "Planung");
        var planung = haus.Sections[0].Id;
        var zaun = await TaskService.SaveAsync(TaskService.New() with { Content = "Zaun", ProjectId = haus.Id }, null);
        var hecke = await TaskService.SaveAsync(TaskService.New() with { Content = "Hecke", ProjectId = haus.Id }, null);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Schnur", ParentId = hecke.Id }, null);
        var window = await TestData.WindowAsync();
        window.ShowProject(haus.Id);
        await TestData.SettleAsync();
        var page = window.TasksPage;
        await page.SetViewAsync(ProjectViews.Board);
        await TestData.SettleAsync();
        var board = page.Board;

        // in the hand: a card follows the pointer in the overlay, says where it goes, the line shows the place; Esc puts it back
        var start = board.CardOf(zaun.Id)!.TranslatePoint(new Point(40, 12), window)!.Value;
        var column = board.AddButtonOf("Planung")!.TranslatePoint(new Point(20, -20), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X + 20, start.Y + 10));
        var drag = TaskDrag.Current;
        Assert.NotNull(drag);
        Assert.IsType<Avalonia.Controls.Primitives.OverlayLayer>(drag.Ghost.GetVisualParent());
        Assert.True(drag.Ghost.IsEffectivelyVisible);
        Assert.True(board.CardOf(zaun.Id)!.Opacity < 1);
        window.MouseMove(column);
        Assert.Equal("Planung", drag.Hint);
        Assert.True(drag.IsLineShown);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.True(drag.IsCancelled);
        Assert.Null(drag.Ghost.GetVisualParent());
        window.MouseUp(column, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Null(TaskService.Find(zaun.Id)!.SectionId);
        Assert.Null(TaskDrag.Current);
        Assert.Equal(1, board.CardOf(zaun.Id)!.Opacity);

        // a card onto a project of the menu: into it, its sub-tasks along; the mark of the menu goes again
        start = board.CardOf(hecke.Id)!.TranslatePoint(new Point(40, 12), window)!.Value;
        var project = window.Menu.ItemOf(TaskSidebar.ProjectKey(arbeit.Id))!.TranslatePoint(new Point(30, 10), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X - 20, start.Y + 10));
        window.MouseMove(project);
        Assert.Equal(TaskSidebar.ProjectKey(arbeit.Id), window.Menu.DropShown);
        Assert.Equal("Arbeit", TaskDrag.Current!.Hint);
        window.MouseUp(project, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(arbeit.Id, TaskService.Find(hecke.Id)!.ProjectId);
        Assert.Equal(arbeit.Id, TaskService.All().Single(task => task.Content == "Schnur").ProjectId);
        Assert.Null(window.Menu.DropShown);

        // the list: a row dragged under the heading of a section goes into it
        await page.SetViewAsync(ProjectViews.List);
        await TestData.SettleAsync();
        var list = page.List;
        var heading = list.GetVisualDescendants().OfType<Border>().First(border => border.Tag is "heading" && Avalonia.Automation.AutomationProperties.GetName(border) == "Planung");
        start = list.RowOf(zaun.Id)!.TranslatePoint(new Point(80, 10), window)!.Value;
        var under = heading.TranslatePoint(new Point(80, heading.Bounds.Height + 6), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X, start.Y + 10));
        window.MouseMove(under);
        Assert.Equal("Planung", TaskDrag.Current!.Hint);
        window.MouseUp(under, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(planung, TaskService.Find(zaun.Id)!.SectionId);

        // a row onto Heute of the menu: today
        start = page.List.RowOf(zaun.Id)!.TranslatePoint(new Point(80, 10), window)!.Value;
        var todayItem = window.Menu.ItemOf(TaskSidebar.TodayKey)!.TranslatePoint(new Point(30, 10), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X - 10, start.Y + 10));
        window.MouseMove(todayItem);
        Assert.Equal("Heute", TaskDrag.Current!.Hint);
        window.MouseUp(todayItem, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(today, TaskService.Find(zaun.Id)!.DueDate);

        // Demnächst: a row dragged under the heading of another day gets that day
        window.ShowUpcoming();
        await TestData.SettleAsync();
        list = window.TasksPage.List;
        var tomorrow = list.GetVisualDescendants().OfType<Border>().Where(border => border.Tag is "heading").ElementAt(1);
        start = list.RowOf(zaun.Id)!.TranslatePoint(new Point(80, 10), window)!.Value;
        under = tomorrow.TranslatePoint(new Point(80, tomorrow.Bounds.Height + 4), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X, start.Y + 10));
        window.MouseMove(under);
        Assert.Equal("Morgen", TaskDrag.Current!.Hint);
        window.MouseUp(under, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(today.AddDays(1), TaskService.Find(zaun.Id)!.DueDate);
        Close(window);
    }

    [AvaloniaFact]
    public async Task Projects_and_labels_are_made_in_their_forms_and_show_in_the_menu()
    {
        await _data.OpenEmptyAsync();
        var window = await TestData.WindowAsync();
        Click(window.Menu.AddProjectButton);
        await TestData.SettleAsync();
        var form = Assert.IsType<ProjectForm>(window.CurrentPage);
        Click(form.SaveButton);
        await TestData.SettleAsync();
        Assert.Empty(ProjectService.List());
        form.NameBox.Text = "Arbeit";
        form.Color.Selected = "#246fe0";
        form.NewSectionBox.Text = "Planung";
        Click(form.AddSectionButton);
        Click(form.SaveButton);
        await TestData.UntilAsync(() => ProjectService.List().Count == 1 && window.CurrentPage is not ProjectForm, "the project is saved and its form closed");
        var project = ProjectService.List()[0];
        Assert.Equal(("Arbeit", "#246fe0", "Planung"), (project.Name, project.Color, project.Sections.Single().Name));
        await TestData.UntilAsync(() => window.Menu.ItemOf(TaskSidebar.ProjectKey(project.Id)) is not null, "the menu lists it");

        window.ShowLabels();
        window.ShowLabelForm(null);
        await TestData.SettleAsync();
        window.LabelForm.NameBox.Text = "telefon";
        Click(window.LabelForm.SaveButton);
        await TestData.UntilAsync(() => LabelService.All().Count == 1, "the label is saved");
        await TestData.UntilAsync(() => window.CurrentPage is LabelsPage, "back on the labels");
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_filter_and_the_completed_list_find_their_tasks()
    {
        await _data.OpenSampleAsync();
        var window = await TestData.WindowAsync();
        window.ShowFilters();
        await TestData.SettleAsync();
        window.FiltersPage.Toolbar.SearchBox.Text = "Angebot";
        await TestData.SettleAsync();
        await TestData.UntilAsync(() => window.FiltersPage.List.Rows.Count == 1, "the search finds one", () => string.Join(", ", window.FiltersPage.List.Rows.Select(row => row.Task.Content)));
        window.FiltersPage.Toolbar.SearchBox.Text = "";
        window.FiltersPage.DueBox.SelectedIndex = 4; // ohne Datum
        await TestData.UntilAsync(() => window.FiltersPage.List.Rows.Count > 0 && window.FiltersPage.List.Rows.All(row => row.Task.DueDate is null), "only tasks without a date");

        window.ShowCompleted();
        await TestData.SettleAsync();
        Assert.True(window.CompletedPage.Table.ItemCount >= 2);
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_quick_add_window_adds_into_the_inbox()
    {
        await _data.OpenEmptyAsync();
        var quick = QuickAddWindow.Open();
        await TestData.SettleAsync();
        quick.Box.Box.Text = "Zahnarzt anrufen morgen 9 Uhr";
        Press(quick.Box.Box, Key.Enter);
        await TestData.UntilAsync(() => quick.Added == "Zahnarzt anrufen", "the task is added");
        var task = TaskService.All().Single();
        Assert.Equal(ProjectService.Inbox()!.Id, task.ProjectId);
        Assert.Equal(new TimeOnly(9, 0), task.DueTime);
        Assert.Null(QuickAddWindow.Current);
        var errors = TestApp.LateErrors.ToList();
        TestApp.LateErrors.Clear();
        Assert.Empty(errors);
    }

    [AvaloniaFact]
    public async Task A_reminder_comes_at_the_time_of_a_task()
    {
        await _data.OpenEmptyAsync();
        var start = new DateTimeOffset(AppClock.Today.ToDateTime(new TimeOnly(13, 59)));
        AppClock.Pin(start);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Anrufen", DueDate = AppClock.Today, DueTime = new TimeOnly(14, 0) }, null);
        Assert.Empty(ReminderService.DueBetween(start.DateTime.AddMinutes(-1), start.DateTime));
        Assert.Equal("Anrufen", ReminderService.DueBetween(start.DateTime, start.DateTime.AddMinutes(2)).Single().Content);
    }

    [AvaloniaFact]
    public async Task In_a_read_only_list_nothing_that_would_change_something_can_be_pressed()
    {
        var folder = Path.Combine(_data.Folder, "Neuer");
        Directory.CreateDirectory(Path.Combine(folder, ".thixdo"));
        await File.WriteAllTextAsync(Path.Combine(folder, ".thixdo", "library.json"), """{ "id": "4f1c0000-0000-0000-0000-000000000000", "name": "Neuer", "formatVersion": 9 }""");
        Directory.CreateDirectory(Path.Combine(folder, "Projekte"));
        await File.WriteAllTextAsync(Path.Combine(folder, "Projekte", "Eingang.json"), """{ "id": "inbox", "name": "Eingang", "isInbox": true }""");
        Directory.CreateDirectory(Path.Combine(folder, "Aufgaben", "Eingang"));
        await File.WriteAllTextAsync(Path.Combine(folder, "Aufgaben", "Eingang", "Alt.json"), """{ "id": "t1", "projectId": "inbox", "content": "Alt", "dueDate": "2020-01-01" }""");
        var library = LibraryService.Save(new LibraryInput { Name = "Neuer", Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        window.ShowInbox();
        await TestData.SettleAsync();
        Assert.False(window.TasksPage.QuickAdd.IsEnabled);
        window.ShowTaskForm("t1");
        await TestData.SettleAsync();
        Assert.False(window.TaskForm.SaveButton.IsEnabled);
        Assert.False(window.TaskForm.CompleteButton.IsEnabled);
        Assert.False(window.TaskForm.DeleteButton.IsEnabled);
        Close(window);
    }

    [AvaloniaFact]
    public async Task Every_page_opens_in_light_and_dark()
    {
        await _data.OpenSampleAsync();
        var window = await TestData.WindowAsync();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = theme;
            window.ShowInbox();
            await TestData.SettleAsync();
            window.ShowToday();
            window.ShowUpcoming();
            window.ShowProject(ProjectService.List()[0].Id);
            await TestData.SettleAsync();
            foreach (var view in new[] { ProjectViews.Board, ProjectViews.Calendar, ProjectViews.List })
            {
                await window.TasksPage.SetViewAsync(view);
                await TestData.SettleAsync(2);
                Assert.Equal(view, window.TasksPage.ShownView);
            }

            window.ShowTaskForm(TaskService.Open().First(task => task.Comments.Count > 0).Id);
            foreach (var tab in Enumerable.Range(0, 4))
            {
                window.TaskForm.Tabs.SelectedIndex = tab;
                await TestData.SettleAsync(2);
            }

            window.ShowTaskForm(null);
            window.ShowFilters();
            window.ShowLabel(LabelService.List()[0].Id);
            window.ShowCompleted();
            window.ShowProjects();
            window.ShowProjectForm(ProjectService.List()[0].Id);
            window.ShowLabels();
            window.ShowLabelForm(null);
            window.ShowLibraries();
            window.ShowLibraryForm(null);
            foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.LibraryTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                await TestData.SettleAsync(2);
            }

            window.ShowAbout();
            await TestData.SettleAsync();
            Assert.NotNull(window.CaptureRenderedFrame());
        }

        Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_version_at_the_foot_of_the_menu_opens_about()
    {
        var window = await TestData.WindowAsync();
        Click(window.VersionButton);
        await TestData.SettleAsync();
        Assert.IsType<AboutPage>(window.CurrentPage);
        Close(window);
    }

    [AvaloniaFact]
    public void No_window_writes_a_colour_of_its_own()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "MatDo"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "MatDo"), "*.axaml", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var offenders = sources.Where(file => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), "(Color\\.Parse|Color\\.FromRgb|SolidColorBrush\\(|\"#[0-9A-Fa-f]{6}\")")).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain(offenders, name => name is not "App.axaml.cs");
    }

    internal static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    /// <summary>Whether the window shows this text where a person sees it.</summary>
    private static bool Shows(Control root, string text) => root.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text && block.IsEffectivelyVisible);

    /// <summary>Closes the window – and nothing a handler threw on the dispatcher went unseen meanwhile.</summary>
    internal static void Close(MainWindow window)
    {
        window.IsExiting = true;
        window.Close();
        var errors = TestApp.LateErrors.ToList();
        TestApp.LateErrors.Clear();
        Assert.Empty(errors.Select(error => error.ToString()));
    }
}
