using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MatDo.Core.Business;
using MatDo.Core.Models;
using MatDo.Controls;
using MatDo.Dialogs;

namespace MatDo.UiTests;

/// <summary>
/// The tab Anhänge of a task (docs/ATTACHMENTS.md): a file chosen in the dialog, files dropped on the page, files pasted from the clipboard, a program refused
/// with its reason, an attachment opened, saved elsewhere and removed after the question; a new task has no tab; a file another computer put into the folder shows on the open page.
/// </summary>
public sealed class AttachmentTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private string File_(string name, int bytes = 64)
    {
        var folder = Path.Combine(_data.Folder, "outside");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static DataTransfer FilesToDrag(params string[] paths)
    {
        var data = new DataTransfer();
        foreach (var path in paths)
        {
            data.Add(DataTransferItem.CreateFile(LocalFile(path)));
        }

        return data;
    }

    [AvaloniaFact]
    public async Task Files_are_chosen_dropped_and_pasted_then_opened_saved_and_removed()
    {
        await _data.OpenEmptyAsync();
        var task = await TaskService.SaveAsync(TaskService.New() with { Content = "Angebot schreiben" }, null);
        var opened = new List<(string Action, string Path)>();
        Core.Platform.FileSystemActions.ForTests = (action, path) => opened.Add((action, path));
        try
        {
            var window = await TestData.WindowAsync();
            window.ShowTaskForm(null);
            await TestData.SettleAsync();
            Assert.False(window.TaskForm.AttachmentsTab.IsVisible);

            window.ShowTaskForm(task.Id);
            await TestData.SettleAsync();
            var form = window.TaskForm;
            var panel = form.Attachments;
            Assert.True(form.AttachmentsTab.IsVisible);
            Assert.True(panel.ChooseButton.IsEnabled);
            Assert.Equal("Anhänge", form.AttachmentsTab.Header);

            // chosen in the dialog
            _data.OpenedFiles.Add(File_("Angebot.pdf", 2048));
            Click(panel.ChooseButton);
            await TestData.UntilAsync(() => panel.Shown.Count == 1, "the chosen file is shown");
            Assert.Equal("Anhänge (1)", form.AttachmentsTab.Header);

            // dropped on the page (the tab Aufgabe is in front): the tab Anhänge comes to the front, the program is refused with its reason
            form.Tabs.SelectedIndex = 0;
            await TestData.SettleAsync();
            var middle = form.TranslatePoint(new Point(form.Bounds.Width / 2, form.Bounds.Height / 2), window)!.Value;
            var drag = FilesToDrag(File_("Skizze.png"), File_("setup.exe"));
            window.DragDrop(middle, RawDragEventType.DragEnter, drag, DragDropEffects.Copy, RawInputModifiers.None);
            window.DragDrop(middle, RawDragEventType.DragOver, drag, DragDropEffects.Copy, RawInputModifiers.None);
            Assert.Same(form.AttachmentsTab, form.Tabs.SelectedItem);
            window.DragDrop(middle, RawDragEventType.Drop, drag, DragDropEffects.Copy, RawInputModifiers.None);
            await TestData.UntilAsync(() => panel.Shown.Count == 2, "the dropped picture is shown");
            Assert.DoesNotContain(panel.Shown, attachment => attachment.Name == "setup.exe");
            var message = form.GetVisualDescendants().OfType<InfoBar>().First(bar => bar.IsVisible);
            Assert.Contains("„setup.exe“: Programme und Skripte lassen sich nicht anhängen.", message.Text, StringComparison.Ordinal);

            // pasted: files copied in Explorer / Finder
            var clipboard = TopLevel.GetTopLevel(form)!.Clipboard!;
            await clipboard.SetFilesAsync([LocalFile(File_("Preisliste.xlsx"))]);
            Click(panel.PasteButton);
            await TestData.UntilAsync(() => panel.Shown.Count == 3, "the pasted file is shown");
            Assert.Equal("Anhänge (3)", form.AttachmentsTab.Header);

            // the row of the PDF: open, save a copy, remove (after the question)
            var row = RowOf(panel, "Angebot.pdf");
            Click(ButtonOf(row, "Öffnen"));
            await TestData.UntilAsync(() => opened.Count == 1, "the system opens the PDF");
            Assert.Equal("open", opened[0].Action);
            Assert.EndsWith(Path.Combine("Anhänge", task.Id, "Angebot.pdf"), opened[0].Path, StringComparison.Ordinal);

            Click(ButtonOf(row, "Speichern unter …"));
            await TestData.UntilAsync(() => _data.SavedFile is { } saved && File.Exists(saved), "the copy is saved");
            Assert.Equal(2048, new FileInfo(_data.SavedFile!).Length);

            Click(ButtonOf(row, "Entfernen"));
            var question = await QuestionAsync(window);
            Assert.Equal("Der Anhang kommt in den Papierkorb der Liste.", question.Message);
            question.Answer(true);
            await TestData.UntilAsync(() => panel.Shown.Count == 2, "the PDF is gone");
            Assert.Equal(2, (await AttachmentService.ListAsync(task)).Count);

            // the history names the files
            form.Tabs.SelectedIndex = 4;
            await TestData.SettleAsync();
            var history = form.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
            Assert.Contains(history, line => line.EndsWith("Anhang entfernt · Angebot.pdf", StringComparison.Ordinal));
            Assert.Contains(history, line => line.EndsWith("Anhang hinzugefügt · Skizze.png", StringComparison.Ordinal));
            Close(window);
        }
        finally
        {
            Core.Platform.FileSystemActions.ForTests = null;
        }
    }

    [AvaloniaFact]
    public async Task Another_computer_adding_a_file_shows_on_the_open_page()
    {
        await _data.OpenEmptyAsync();
        var task = await TaskService.SaveAsync(TaskService.New() with { Content = "Rasen mähen" }, null);
        var window = await TestData.WindowAsync();
        window.ShowTaskForm(task.Id);
        await TestData.SettleAsync();
        var panel = window.TaskForm.Attachments;
        Assert.Empty(panel.Shown);

        // a file put into the task's folder by hand (Explorer on another computer) shows with the next change of the list
        var folder = Path.Combine(LibraryService.CurrentRoot!, "Anhänge", task.Id);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "Rechnung.pdf"), "%PDF");
        await TaskService.SaveAsync(TaskService.Find(task.Id)! with { Description = "bis Samstag" }, TaskService.Find(task.Id));
        await TestData.UntilAsync(() => panel.Shown.Count == 1, "the file shows");
        Close(window);
    }

    private static Control RowOf(AttachmentPanel panel, string name) =>
        panel.GetVisualDescendants().OfType<DockPanel>().First(row => Avalonia.Automation.AutomationProperties.GetName(row) == name);

    private static Button ButtonOf(Control row, string name) =>
        row.GetVisualDescendants().OfType<Button>().First(button => Avalonia.Automation.AutomationProperties.GetName(button) == name);

    private static async Task<ConfirmDialog> QuestionAsync(Window owner)
    {
        await TestData.UntilAsync(() => owner.OwnedWindows.OfType<ConfirmDialog>().Any(), "the question is open");
        return owner.OwnedWindows.OfType<ConfirmDialog>().Single();
    }

    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Close(MainWindow window) => WindowTests.Close(window);

    /// <summary>A file of this computer as the storage item a drag or the clipboard carries (Avalonia's own file of the BCL: user code cannot implement <see cref="IStorageFile"/>).</summary>
    private static IStorageFile LocalFile(string path) =>
        (IStorageFile)Activator.CreateInstance(typeof(IStorageFile).Assembly.GetType("Avalonia.Platform.Storage.FileIO.BclStorageFile", throwOnError: true)!, new FileInfo(path))!;
}
