using ThixDo.Core.Infrastructure;
using ThixDo.Core.Models;

namespace ThixDo.Core.Business;

/// <summary>
/// A sample list ("Privat") made through the services – and the quick add –, so its files are what a person would make: the inbox, four projects (one a
/// favourite, one with sections), labels, tasks overdue, today, in the next days and without a date, repeating ones, sub-tasks, a deadline, comments and
/// check-offs. The tests, the self test and the snapshots use it. Dates are relative to the clock (the snapshots pin it).
/// </summary>
public static class SampleLibrary
{
    public const string LibraryName = "Privat";

    public static async Task<Library> CreateAsync(string folder, string name = LibraryName)
    {
        Directory.CreateDirectory(folder);
        var library = LibraryService.Save(new LibraryInput { Name = name, Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        await FillAsync();
        return library;
    }

    /// <summary>Fills the open (empty) list with the sample records.</summary>
    public static async Task FillAsync()
    {
        var today = AppClock.Today;
        var wichtig = await LabelService.SaveAsync(LabelService.New() with { Name = "wichtig", Color = "#d03d33", IsFavorite = true }, null);
        var telefon = await LabelService.SaveAsync(LabelService.New() with { Name = "telefon", Color = "#14aaf5" }, null);
        var warten = await LabelService.SaveAsync(LabelService.New() with { Name = "warten", Color = "#c9a400" }, null);

        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus und Garten", Color = "#299438", IsFavorite = true }, null);
        haus = await ProjectService.AddSectionAsync(haus, "Planung");
        haus = await ProjectService.AddSectionAsync(haus, "Erledigen");
        var arbeit = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Arbeit", Color = "#246fe0" }, null);
        var einkauf = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Einkauf", Color = "#eb8909" }, null);
        await ProjectService.SaveAsync(ProjectService.New() with { Name = "Urlaub 2027", Color = "#884dff" }, null);
        var planung = haus.Sections[0].Id;
        var erledigen = haus.Sections[1].Id;

        // the inbox: what came in by the quick add
        await QuickAddService.AddAsync("Zahnarzt anrufen morgen 9:30 @telefon");
        await QuickAddService.AddAsync("Steuererklärung abgeben {in 3 Wochen} p1 @wichtig");
        await QuickAddService.AddAsync("Buch zurückgeben");

        // Haus und Garten, with sections, sub-tasks and a repeating task
        var rasen = await Save(new TaskItem { ProjectId = haus.Id, SectionId = erledigen, Content = "Rasen mähen", DueDate = today.AddDays(-1), Recurrence = "w:1", RecurrenceText = "jede Woche", Priority = 3 });
        await Save(new TaskItem { ProjectId = haus.Id, SectionId = erledigen, Content = "Hecke schneiden", DueDate = today.AddDays(4), Priority = 4 });
        var beet = await Save(new TaskItem { ProjectId = haus.Id, SectionId = planung, Content = "Hochbeet bauen", Description = "Lärche, 2 × 1 m, mit Wühlmausgitter", DueDate = today.AddDays(9), Priority = 2 });
        await Save(new TaskItem { ProjectId = haus.Id, SectionId = planung, ParentId = beet.Id, Content = "Holz bestellen", DueDate = today.AddDays(2), Labels = [telefon.Id] });
        await Save(new TaskItem { ProjectId = haus.Id, SectionId = planung, ParentId = beet.Id, Content = "Erde besorgen" });
        await Save(new TaskItem { ProjectId = haus.Id, Content = "Dachrinne reinigen", Recurrence = "m:6", RecurrenceText = "alle 6 Monate", DueDate = today.AddDays(12) });

        // Arbeit: today, with a time and a deadline, labels, a comment
        var angebot = await Save(new TaskItem
        {
            ProjectId = arbeit.Id,
            Content = "Angebot für Becker schreiben",
            DueDate = today,
            DueTime = new TimeOnly(14, 0),
            DeadlineDate = today.AddDays(2),
            Priority = 1,
            Labels = [wichtig.Id],
        });
        await TaskService.AddCommentAsync(angebot, "Preise vom letzten Jahr plus 5 %.");
        await Save(new TaskItem { ProjectId = arbeit.Id, Content = "Wochenbericht", DueDate = today, Recurrence = "w:1:5", RecurrenceText = "jeden Freitag", Priority = 2 });
        await Save(new TaskItem { ProjectId = arbeit.Id, Content = "Rückmeldung von Jana", DueDate = today.AddDays(1), Labels = [warten.Id] });
        await Save(new TaskItem { ProjectId = arbeit.Id, Content = "Server-Zertifikat erneuern", DueDate = today.AddDays(-2), Priority = 2, Labels = [wichtig.Id] });

        // Einkauf: checked off, and a list without dates
        var milch = await Save(new TaskItem { ProjectId = einkauf.Id, Content = "Milch", Recurrence = "d:3", RecurrenceText = "alle 3 Tage", DueDate = today.AddDays(-3) });
        await TaskService.CompleteAsync(milch);
        await Save(new TaskItem { ProjectId = einkauf.Id, Content = "Kaffeebohnen" });
        await Save(new TaskItem { ProjectId = einkauf.Id, Content = "Glühbirnen E27" });
        var batterien = await Save(new TaskItem { ProjectId = einkauf.Id, Content = "Batterien AA" });
        await TaskService.CompleteAsync(batterien);
        await TaskService.CompleteAsync(TaskService.Find(rasen.Id)!);
    }

    private static Task<TaskItem> Save(TaskItem task) => TaskService.SaveAsync(task with { Source = TaskSources.App }, null);
}
