using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Tests;

/// <summary>
/// Attachments of a MatDo list against <see cref="FakeMatDo"/> (docs/ATTACHMENTS.md › MatDo server): a file goes up and comes back in the task (never in a
/// PATCH), it is downloaded once into the cache of the list and opened from there, another member's attachment cannot be removed, MatDo's refusal is the
/// page's sentence, without the connection nothing is queued, a MatDo without the feature takes none.
/// </summary>
public sealed class MatDoAttachmentTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatDo _server = new();

    public MatDoAttachmentTests() => MatDoClient.HandlerForTests = () => _server;

    public void Dispose() => _data.Dispose();

    private async Task<TaskItem> OpenWithTaskAsync()
    {
        var task = _server.AddElsewhere("Angebot schreiben");
        var library = LibraryService.Save(new LibraryInput { Name = "Firma", Kind = LibraryKind.MatDo, ServerUrl = FakeMatDo.Server, Token = _server.IssueToken(), AccountName = "Anna" });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return TaskService.Find(task.Id)!;
    }

    private string Source(string name, int bytes = 64)
    {
        var folder = _data.Path_("outside");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Enumerable.Range(0, bytes).Select(value => (byte)value).ToArray());
        return path;
    }

    [Fact]
    public async Task A_file_goes_up_is_downloaded_once_and_removed()
    {
        var task = await OpenWithTaskAsync();
        Assert.Null(AttachmentService.UnavailableReason);

        var result = await AttachmentService.AddFilesAsync(task, [Source("Angebot.pdf", 300), Source("setup.exe")]);
        var added = result.Added.Single();
        Assert.Equal(("Angebot.pdf", 300L, "Anna"), (added.Name, added.Size, added.AddedBy));
        Assert.Equal("setup.exe", result.Refused.Single().Name);
        Assert.Contains($"POST tasks/{task.Id}/attachments", _server.Requests);
        Assert.Single(TaskService.Find(task.Id)!.Attachments!);
        Assert.Equal(300, _server.Files[added.Id].Length);

        // opened: downloaded into the cache of the list once, then taken from there
        await AttachmentService.OpenAsync(added);
        await AttachmentService.OpenAsync(added);
        Assert.Equal(1, _server.Requests.Count(request => request == $"GET attachments/{added.Id}"));
        var opened = _data.Actions.Where(action => action.Action == "open").Select(action => action.Path).Distinct().Single();
        Assert.StartsWith(AppPaths.LibraryDirectory(LibraryService.Current!.Id), opened, StringComparison.Ordinal);
        Assert.Equal(300, new FileInfo(opened).Length);

        // a change of the task never sends the attachments
        await TaskService.SaveAsync(TaskService.Find(task.Id)! with { Priority = 1 }, TaskService.Find(task.Id));
        Assert.DoesNotContain(_server.Patches, patch => patch.ContainsKey("attachments"));

        await AttachmentService.RemoveAsync(added);
        Assert.Empty(await AttachmentService.ListAsync(TaskService.Find(task.Id)!));
        Assert.Empty(_server.Files);
        Assert.False(File.Exists(opened));
    }

    [Fact]
    public async Task Another_members_attachment_is_shown_but_not_removed_and_the_feed_brings_new_ones()
    {
        var task = await OpenWithTaskAsync();
        var bens = _server.AttachAs(task.Id, "Skizze.png", [1, 2, 3], "2", "Ben");
        await LibraryService.PollAsync();
        var file = (await AttachmentService.ListAsync(TaskService.Find(task.Id)!)).Single();
        Assert.Equal((bens, "Ben", false), (file.Id, file.AddedBy, file.CanRemove));
        var error = await Assert.ThrowsAsync<BusinessException>(() => AttachmentService.RemoveAsync(file));
        Assert.Contains("angehängt hat", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_server.Requests, request => request.StartsWith("DELETE attachments", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_the_connection_nothing_is_queued_and_an_older_matdo_takes_none()
    {
        var task = await OpenWithTaskAsync();
        _server.IsOffline = true;
        var error = await Assert.ThrowsAsync<BusinessException>(() => AttachmentService.AddFilesAsync(task, [Source("Notiz.txt")]));
        Assert.Contains("Verbindung", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, ((MatDoSource)LibraryService.Session!.Source).QueuedCount);

        _server.IsOffline = false;
        _server.WithoutAttachments = true;
        var id = LibraryService.Current!.Id;
        LibraryService.Close();
        await LibraryService.OpenAsync(id);
        Assert.Contains("aktualisiere MatDo", AttachmentService.UnavailableReason, StringComparison.Ordinal);
        Assert.Empty(await AttachmentService.ListAsync(TaskService.Find(task.Id)!));
    }
}
