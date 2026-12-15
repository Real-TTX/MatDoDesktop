using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Dialogs;

namespace MatDo.Controls;

/// <summary>
/// The context menu of a card of the board and of a task in the calendar: open, a day (today, tomorrow, no date), the priority, another column (the
/// board), delete. The rows of <see cref="TaskList"/> keep their own menu (with „Verschieben nach“ a project).
/// </summary>
internal static class TaskMenu
{
    public static MenuFlyout For(TaskItem task, Action open, Func<Func<Task>, Task<bool>> run, Control owner, Func<IReadOnlyList<(string Name, Func<Task> Move)>>? columns = null)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var today = AppClock.Today;
            var writable = LibraryService.CanWrite;
            menu.Items.Add(Item(T("Öffnen", "Open"), "edit", () =>
            {
                open();
                return Task.CompletedTask;
            }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Heute", "Today"), "calendar", () => run(() => TaskService.ScheduleOnAsync(task, today)), writable));
            menu.Items.Add(Item(T("Morgen", "Tomorrow"), "sun", () => run(() => TaskService.ScheduleOnAsync(task, today.AddDays(1))), writable));
            menu.Items.Add(Item(T("Kein Datum", "No date"), "x", () => run(() => TaskService.ScheduleOnAsync(task, null)), writable));
            var priority = new MenuItem { Header = T("Priorität", "Priority"), Icon = new MatIcon { Icon = "alert", Size = 16 }, IsEnabled = writable };
            for (var level = 1; level <= 4; level++)
            {
                var chosen = level;
                var item = Item(TaskFormat.Priority(level), task.Priority == level ? "check" : "circle", () => run(() => TaskService.SetPriorityAsync(task, chosen)));
                ((MatIcon)item.Icon!).Use(MatIcon.ForegroundProperty, TaskCells.PriorityColor(level));
                priority.Items.Add(item);
            }

            menu.Items.Add(priority);
            if (columns?.Invoke() is { Count: > 0 } targets)
            {
                var move = new MenuItem { Header = T("In Spalte", "To column"), Icon = new MatIcon { Icon = "columns", Size = 16 }, IsEnabled = writable };
                foreach (var (name, action) in targets)
                {
                    move.Items.Add(Item(name, "arrow-right", action));
                }

                menu.Items.Add(move);
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Löschen …", "Delete …"), "trash", async () =>
            {
                var children = TaskRules.DescendantsOf(task.Id, TaskService.All()).Count;
                if (await ConfirmDialog.AskAsync(Ui.WindowOf(owner), F("„{0}“ löschen?", "Delete “{0}”?", task.Content),
                        children > 0 ? F("Die Aufgabe und ihre {0} Unteraufgaben kommen in den Papierkorb der Liste.", "The task and its {0} sub-tasks go to the list’s trash.", children) : T("Die Aufgabe kommt in den Papierkorb der Liste.", "The task goes to the list’s trash."), T("Löschen", "Delete"), isDestructive: true))
                {
                    await run(() => TaskService.DeleteAsync(task));
                }
            }, writable && !AccessPolicy.IsDeleteDisabled));
        };
        menu.Items.Add(new MenuItem { Header = "…" });
        return menu;
    }

    public static MenuItem Item(string header, string icon, Func<Task> action, bool isEnabled = true) => new()
    {
        Header = header,
        Icon = new MatIcon { Icon = icon, Size = 16 },
        IsEnabled = isEnabled,
        Command = new Command(action),
    };

    /// <summary>Runs a change: its error at the page's message (or the log without one).</summary>
    public static async Task<bool> RunAsync(InfoBar? message, Func<Task> action)
    {
        if (message is not null)
        {
            return await PageActions.RunAsync(message, action);
        }

        try
        {
            await action();
            return true;
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Task view: {exception.Message}");
            return false;
        }
    }

    internal sealed class Command(Func<Task> action) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public async void Execute(object? parameter) => await action();
    }
}

/// <summary>A flyout with a quick add box whose defaults are a column of the board or a day of the calendar (MatDo's QuickAddContext of that place).</summary>
internal static class QuickAddFlyouts
{
    public static Flyout Make(QuickAddDefaults defaults, string where, InfoBar? message, Action added)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        flyout.Opening += (_, _) =>
        {
            var box = new QuickAddBox { Defaults = defaults, Message = message, Width = 460 };
            box.Added += (_, task) =>
            {
                message?.Show(F("„{0}“ ist hinzugefügt – {1}.", "“{0}” is added – {1}.", task.Content, where), InfoSeverity.Success);
                flyout.Hide();
                added();
            };
            var heading = new TextBlock { Text = F("Neue Aufgabe {0}", "New task {0}", where), Margin = new Thickness(0, 0, 0, 8) }.Themed("MatText.Muted");
            flyout.Content = new StackPanel { Margin = new Thickness(4), Children = { heading, box } };
            Ui.Post(box.FocusBox);
        };
        return flyout;
    }
}
