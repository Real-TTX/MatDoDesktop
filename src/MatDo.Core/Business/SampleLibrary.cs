using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Core.Business;

/// <summary>
/// A sample list ("Privat") made through the services – and the quick add –, so its files are what a person would make: the inbox, four projects (one a
/// favourite, one with sections), labels, tasks overdue, today, in the next days and without a date, repeating ones, sub-tasks, a deadline, comments and
/// check-offs. The tests, the self test and the snapshots use it. Dates are relative to the clock (the snapshots pin it).
/// </summary>
public static class SampleLibrary
{
    public static string LibraryName => T("Privat", "Personal");

    public static async Task<Library> CreateAsync(string folder, string? name = null)
    {
        Directory.CreateDirectory(folder);
        var library = LibraryService.Save(new LibraryInput { Name = name ?? LibraryName, Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        await FillAsync();
        return library;
    }

    /// <summary>Fills the open (empty) list with the sample records.</summary>
    public static async Task FillAsync()
    {
        var today = AppClock.Today;
        var wichtig = await LabelService.SaveAsync(LabelService.New() with { Name = T("wichtig", "important"), Color = "#d03d33", IsFavorite = true }, null);
        var telefon = await LabelService.SaveAsync(LabelService.New() with { Name = T("telefon", "phone"), Color = "#14aaf5" }, null);
        var warten = await LabelService.SaveAsync(LabelService.New() with { Name = T("warten", "waiting"), Color = "#c9a400" }, null);

        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = T("Haus und Garten", "Home and garden"), Color = "#299438", IsFavorite = true }, null);
        haus = await ProjectService.AddSectionAsync(haus, T("Planung", "Planning"));
        haus = await ProjectService.AddSectionAsync(haus, T("Erledigen", "To do"));
        var arbeit = await ProjectService.SaveAsync(ProjectService.New() with { Name = T("Arbeit", "Work"), Color = "#246fe0" }, null);
        var einkauf = await ProjectService.SaveAsync(ProjectService.New() with { Name = T("Einkauf", "Shopping"), Color = "#eb8909" }, null);
        await ProjectService.SaveAsync(ProjectService.New() with { Name = T("Urlaub 2027", "Vacation 2027"), Color = "#884dff" }, null);
        var planung = haus.Sections[0].Id;
        var erledigen = haus.Sections[1].Id;

        // the inbox: what came in by the quick add
        await QuickAddService.AddAsync(T("Zahnarzt anrufen morgen 9:30 @telefon", "Call the dentist tomorrow 9:30 @phone"));
        await QuickAddService.AddAsync(T("Steuererklärung abgeben {in 3 Wochen} p1 @wichtig", "File the tax return {in 3 weeks} p1 @important"));
        await QuickAddService.AddAsync(T("Buch zurückgeben", "Return the book"));

        // Haus und Garten, with sections, sub-tasks and a repeating task
        var rasen = await Save(new TaskItem { ProjectId = haus.Id, SectionId = erledigen, Content = T("Rasen mähen", "Mow the lawn"), DueDate = today.AddDays(-1), Recurrence = "w:1", RecurrenceText = T("jede Woche", "every week"), Priority = 3 });
        await Save(new TaskItem { ProjectId = haus.Id, SectionId = erledigen, Content = T("Hecke schneiden", "Trim the hedge"), DueDate = today.AddDays(4), Priority = 4 });
        var beet = await Save(new TaskItem { ProjectId = haus.Id, SectionId = planung, Content = T("Hochbeet bauen", "Build a raised bed"), Description = T("Lärche, 2 × 1 m, mit Wühlmausgitter", "Larch, 2 × 1 m, with vole mesh"), DueDate = today.AddDays(9), Priority = 2 });
        await Save(new TaskItem { ProjectId = haus.Id, SectionId = planung, ParentId = beet.Id, Content = T("Holz bestellen", "Order wood"), DueDate = today.AddDays(2), Labels = [telefon.Id] });
        await Save(new TaskItem { ProjectId = haus.Id, SectionId = planung, ParentId = beet.Id, Content = T("Erde besorgen", "Get soil") });
        await Save(new TaskItem { ProjectId = haus.Id, Content = T("Dachrinne reinigen", "Clean the gutter"), Recurrence = "m:6", RecurrenceText = T("alle 6 Monate", "every 6 months"), DueDate = today.AddDays(12) });

        // Arbeit: today, with a time and a deadline, labels, a comment
        var angebot = await Save(new TaskItem
        {
            ProjectId = arbeit.Id,
            Content = T("Angebot für Becker schreiben", "Write the quote for Becker"),
            DueDate = today,
            DueTime = new TimeOnly(14, 0),
            DurationMinutes = 90,
            DeadlineDate = today.AddDays(2),
            Priority = 1,
            Labels = [wichtig.Id],
        });
        await TaskService.AddCommentAsync(angebot, T("Preise vom letzten Jahr plus 5 %.", "Last year’s prices plus 5%."));
        await Save(new TaskItem { ProjectId = arbeit.Id, Content = T("Wochenbericht", "Weekly report"), DueDate = today, DurationMinutes = 45, Recurrence = "w:1:5", RecurrenceText = T("jeden Freitag", "every Friday"), Priority = 2 });
        await Save(new TaskItem { ProjectId = arbeit.Id, Content = T("Rückmeldung von Jana", "Feedback from Jana"), DueDate = today.AddDays(1), Labels = [warten.Id] });
        await Save(new TaskItem { ProjectId = arbeit.Id, Content = T("Server-Zertifikat erneuern", "Renew the server certificate"), DueDate = today.AddDays(-2), Priority = 2, Labels = [wichtig.Id] });

        // Einkauf: checked off, and a list without dates
        var milch = await Save(new TaskItem { ProjectId = einkauf.Id, Content = T("Milch", "Milk"), Recurrence = "d:3", RecurrenceText = T("alle 3 Tage", "every 3 days"), DueDate = today.AddDays(-3) });
        await TaskService.CompleteAsync(milch);
        await Save(new TaskItem { ProjectId = einkauf.Id, Content = T("Kaffeebohnen", "Coffee beans") });
        await Save(new TaskItem { ProjectId = einkauf.Id, Content = T("Glühbirnen E27", "Light bulbs E27") });
        var batterien = await Save(new TaskItem { ProjectId = einkauf.Id, Content = T("Batterien AA", "Batteries AA") });
        await TaskService.CompleteAsync(batterien);
        await TaskService.CompleteAsync(TaskService.Find(rasen.Id)!);
    }

    private static Task<TaskItem> Save(TaskItem task) => TaskService.SaveAsync(task with { Source = TaskSources.App }, null);
}
