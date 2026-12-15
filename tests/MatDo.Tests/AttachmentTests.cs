using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Tests;

/// <summary>
/// Attachments of folder lists (docs/ATTACHMENTS.md): the files of <c>Anhänge/&lt;task id&gt;/</c> with a journal line, a taken name numbered, the limits (size,
/// programs, folders, how many), open / save a copy / remove into the trash, deleting a task takes them along, another computer sees them, a file put there
/// by hand counts; the MatCloud list and MatDo lists take none (yet).
/// </summary>
public sealed class AttachmentTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private string Source(string name, int bytes = 100)
    {
        var folder = _data.Path_("outside");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Enumerable.Range(0, bytes).Select(value => (byte)value).ToArray());
        return path;
    }

    [Fact]
    public async Task Files_lie_readable_in_the_folder_of_the_task_with_a_journal_line()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var task = await TestData.TaskAsync("Angebot schreiben");

        var result = await AttachmentService.AddFilesAsync(task, [Source("Angebot Becker.pdf", 2048), Source("Foto.jpg")]);
        Assert.Empty(result.Refused);
        Assert.Equal(["Angebot Becker.pdf", "Foto.jpg"], result.Added.Select(attachment => attachment.Name));
        var folder = Path.Combine(root, "Anhänge", task.Id);
        Assert.Equal(2048, new FileInfo(Path.Combine(folder, "Angebot Becker.pdf")).Length);
        Assert.Empty(Directory.GetFiles(folder, ".tmp-*"));

        // the same name again gets a number; the record of the task is not touched
        var again = await AttachmentService.AddFilesAsync(TaskService.Find(task.Id)!, [Source("Foto.jpg")]);
        Assert.Equal("Foto (2).jpg", again.Added.Single().Name);
        Assert.Equal(task.Revision, TaskService.Find(task.Id)!.Revision);

        var listed = await AttachmentService.ListAsync(task);
        Assert.Equal(3, listed.Count);
        Assert.Equal(new HashSet<string> { "Angebot Becker.pdf", "Foto.jpg", "Foto (2).jpg" }, listed.Select(attachment => attachment.Name).ToHashSet());

        var history = TaskService.HistoryOf(task).Where(entry => LibraryLayout.IsAttachmentPath(entry.Path)).ToList();
        Assert.Equal(3, history.Count);
        Assert.All(history, entry => Assert.Equal("Anhang hinzugefügt", entry.Summary));
        Assert.Contains(history, entry => entry.Path == $"Anhänge/{task.Id}/Foto (2).jpg");
    }

    [Fact]
    public async Task Too_large_programs_folders_and_missing_files_are_refused_the_others_attached()
    {
        await _data.OpenNewAsync();
        var task = await TestData.TaskAsync("Rechnung prüfen");
        var large = Source("Video.mp4", 1);
        await using (var stream = new FileStream(large, FileMode.Open))
        {
            stream.SetLength(AttachmentRules.MaxBytes + 1);
        }

        var folder = _data.Path_("outside", "Ordner");
        Directory.CreateDirectory(folder);
        var result = await AttachmentService.AddFilesAsync(task, [large, Source("setup.exe"), Source("start.ps1"), folder, _data.Path_("outside", "fehlt.pdf"), Source("Rechnung.pdf")]);

        Assert.Equal("Rechnung.pdf", result.Added.Single().Name);
        Assert.Equal(["Video.mp4", "setup.exe", "start.ps1", "Ordner", "fehlt.pdf"], result.Refused.Select(file => file.Name));
        Assert.Contains("zu groß", result.Refused[0].Reason, StringComparison.Ordinal);
        Assert.Contains("Programme", result.Refused[1].Reason, StringComparison.Ordinal);
        Assert.Contains("Ordner", result.Refused[3].Reason, StringComparison.Ordinal);

        Assert.Null(AttachmentRules.Check("Bild.png", AttachmentRules.MaxBytes, AttachmentRules.MaxPerTask - 1));
        Assert.NotNull(AttachmentRules.Check("Bild.png", 10, AttachmentRules.MaxPerTask));
        Assert.True(AttachmentRules.IsProgram("RUN.CMD"));
        Assert.True(AttachmentRules.IsProgram("tool.exe."));
        Assert.False(AttachmentRules.IsProgram("Bericht.docx"));
    }

    [Theory]
    [InlineData("Angebot: Becker?.pdf", "Angebot Becker.pdf")]
    [InlineData("CON.txt", "CON_.txt")]
    [InlineData(".versteckt", "versteckt")]
    [InlineData("ohne Endung", "ohne Endung")]
    [InlineData("a.tmp-1.pdf", "a tmp-1.pdf")]
    public void Names_are_made_safe_and_keep_their_extension(string name, string expected) => Assert.Equal(expected, LibraryLayout.SafeFileName(name));

    [Fact]
    public void A_long_name_keeps_its_extension()
    {
        var safe = LibraryLayout.SafeFileName(new string('x', 200) + ".pdf");
        Assert.EndsWith(".pdf", safe, StringComparison.Ordinal);
        Assert.Equal(LibraryLayout.MaxNameLength, safe.Length);
    }

    [Fact]
    public async Task Open_save_a_copy_and_remove_into_the_trash()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var task = await TestData.TaskAsync("Belege sammeln");
        var attachment = (await AttachmentService.AddFilesAsync(task, [Source("Beleg.pdf", 300)])).Added.Single();

        await AttachmentService.OpenAsync(attachment);
        Assert.Equal(("open", Path.Combine(root, "Anhänge", task.Id, "Beleg.pdf")), _data.Actions.Single());

        var copy = _data.Path_("outside", "Kopie.pdf");
        await AttachmentService.SaveCopyAsync(attachment, copy);
        Assert.Equal(300, new FileInfo(copy).Length);

        await AttachmentService.RemoveAsync(attachment);
        Assert.Empty(await AttachmentService.ListAsync(task));
        Assert.False(Directory.Exists(Path.Combine(root, "Anhänge", task.Id)));
        Assert.Single(Directory.GetFiles(Path.Combine(root, ".thixdo", "trash"), "Beleg.pdf", SearchOption.AllDirectories));
        Assert.Contains(TaskService.HistoryOf(task), entry => entry.Summary == "Anhang entfernt" && entry.Path == $"Anhänge/{task.Id}/Beleg.pdf");
        await Assert.ThrowsAsync<BusinessException>(() => AttachmentService.RemoveAsync(attachment));
    }

    [Fact]
    public async Task A_program_put_into_the_folder_by_hand_is_listed_but_never_opened()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var task = await TestData.TaskAsync("Drucker einrichten");
        var folder = Path.Combine(root, "Anhänge", task.Id);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "treiber.exe"), "MZ");
        await File.WriteAllTextAsync(Path.Combine(folder, "Anleitung.txt"), "Schritt 1");
        await File.WriteAllTextAsync(Path.Combine(folder, ".tmp-0a1b"), "halb");
        await File.WriteAllTextAsync(Path.Combine(folder, ".DS_Store"), "");

        var listed = await AttachmentService.ListAsync(task);
        Assert.Equal(new HashSet<string> { "Anleitung.txt", "treiber.exe" }, listed.Select(attachment => attachment.Name).ToHashSet());
        var program = listed.Single(attachment => attachment.Name == "treiber.exe");
        await Assert.ThrowsAsync<BusinessException>(() => AttachmentService.OpenAsync(program));
        Assert.Empty(_data.Actions);

        var copy = _data.Path_("treiber.exe");
        await AttachmentService.SaveCopyAsync(program, copy);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public async Task Deleting_a_task_puts_its_attachments_and_those_of_its_sub_tasks_into_the_trash()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var task = await TestData.TaskAsync("Umzug");
        var child = await TestData.TaskAsync("Kartons", parentId: task.Id);
        await AttachmentService.AddFilesAsync(task, [Source("Mietvertrag.pdf")]);
        await AttachmentService.AddFilesAsync(child, [Source("Liste.txt")]);

        await TaskService.DeleteAsync(TaskService.Find(task.Id)!);
        Assert.False(Directory.Exists(Path.Combine(root, "Anhänge", task.Id)));
        Assert.False(Directory.Exists(Path.Combine(root, "Anhänge", child.Id)));
        var batch = Directory.GetDirectories(Path.Combine(root, ".thixdo", "trash")).Single();
        Assert.True(File.Exists(Path.Combine(batch, "Anhänge", task.Id, "Mietvertrag.pdf")));
        Assert.True(File.Exists(Path.Combine(batch, "Anhänge", child.Id, "Liste.txt")));
    }

    [Fact]
    public async Task Another_computer_sees_an_attachment_with_its_next_look_at_the_journals()
    {
        var library = await _data.OpenNewAsync();
        var folder = LibraryService.CurrentRoot!;
        var task = await TestData.TaskAsync("Angebot schreiben");
        Assert.False(await LibraryService.PollAsync());

        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(folder);
        await AttachmentService.AddFilesAsync(TaskService.Find(task.Id)!, [Source("Skizze.png")]);

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync(library.Id);
        Assert.True(await LibraryService.PollAsync());
        var attachment = (await AttachmentService.ListAsync(TaskService.Find(task.Id)!)).Single();
        Assert.Equal("Skizze.png", attachment.Name);
        Assert.Equal("BEN-PC", TaskService.HistoryOf(task).Single(entry => entry.Summary == "Anhang hinzugefügt").Device);
        Assert.False(await LibraryService.PollAsync());
    }

    [Fact]
    public async Task A_new_task_and_a_read_only_list_take_no_attachments()
    {
        await _data.OpenNewAsync();
        var path = Source("Notiz.txt");
        var error = await Assert.ThrowsAsync<BusinessException>(() => AttachmentService.AddFilesAsync(TaskService.New() with { Content = "Neu" }, [path]));
        Assert.Contains("Speichere die Aufgabe zuerst", error.Message, StringComparison.Ordinal);
        Assert.Empty(await AttachmentService.ListAsync(TaskService.New()));
    }

    [Fact]
    public void The_matcloud_list_and_matdo_lists_take_no_attachments_yet()
    {
        using var cloud = new FolderSource(new Library { Name = "MatCloud", Kind = LibraryKind.Cloud, FolderPath = _data.Path_("cloud") }, Guid.NewGuid(), "ANNA-PC", null);
        using var folder = new FolderSource(new Library { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = _data.Path_("privat") }, Guid.NewGuid(), "ANNA-PC", null);
        using var matDo = new MatDoSource(new Library { Name = "Firma", Kind = LibraryKind.MatDo, ServerUrl = "https://do.example.com" }, "mdo_test");
        Assert.Contains("MatCloud", cloud.AttachmentsUnavailableReason, StringComparison.Ordinal);
        Assert.Null(folder.AttachmentsUnavailableReason);
        Assert.Contains("MatDo", matDo.AttachmentsUnavailableReason, StringComparison.Ordinal);
    }
}
