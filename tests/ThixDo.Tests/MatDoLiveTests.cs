using ThixDo.Core.Business;
using ThixDo.Core.Infrastructure;
using ThixDo.Core.Models;
using ThixDo.Core.Sources;

namespace ThixDo.Tests;

/// <summary>
/// One round against a real MatDo (only when <c>THIXDO_MATDO_URL</c> and <c>THIXDO_MATDO_TOKEN</c> are set – a test MatDo, never a person's server;
/// without them the test does nothing): the feed, the server's quick add and parse, a change of one field, a check-off and reopen, a comment, the
/// deletion, the view of the inbox switched and back. It leaves nothing behind.
/// </summary>
public sealed class MatDoLiveTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task A_real_MatDo_is_a_list()
    {
        var url = Environment.GetEnvironmentVariable("THIXDO_MATDO_URL");
        var token = Environment.GetEnvironmentVariable("THIXDO_MATDO_TOKEN");
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(token))
        {
            return;
        }

        var me = await LibraryService.CheckMatDoAsync(url, token);
        Assert.NotEmpty(me.Name);
        var library = LibraryService.Save(new LibraryInput { Name = "MatDo live", Kind = LibraryKind.MatDo, ServerUrl = url, Token = token, AccountName = me.Name });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Assert.Equal(LibraryState.Ready, LibraryService.Status.State);
        Assert.NotNull(ProjectService.Inbox());

        var marker = $"ThixDo-Livetest {Guid.NewGuid():N}"[..28];
        var preview = await QuickAddService.PreviewAsync($"{marker} morgen 9 Uhr p2");
        Assert.Equal(2, preview.Priority);
        Assert.Contains(preview.Marks, mark => mark.Kind == Core.Parsing.TokenKind.Date);

        var task = await QuickAddService.AddAsync($"{marker} morgen 9 Uhr p2 jeden Montag");
        try
        {
            Assert.Equal(marker, task.Content);
            Assert.Equal(new TimeOnly(9, 0), task.DueTime);
            Assert.Equal("w:1:1", task.Recurrence);
            Assert.All(task.Id, character => Assert.True(char.IsAsciiDigit(character)));

            var changed = await TaskService.SaveAsync(task with { Description = "aus ThixDo" }, task);
            Assert.Equal("aus ThixDo", changed.Description);
            Assert.Equal(2, changed.Priority);

            var moved = await TaskService.CompleteAsync(changed);
            Assert.False(moved.IsCompleted);
            Assert.True(moved.DueDate > task.DueDate);
            var back = await TaskService.ReopenAsync(moved);
            Assert.Equal(task.DueDate, back.DueDate);

            var commented = await TaskService.AddCommentAsync(back, "Kommentar aus ThixDo");
            Assert.Contains(commented.Comments, comment => comment.Text == "Kommentar aus ThixDo");

            Assert.True(await LibraryService.PollAsync() || TaskService.Find(task.Id) is not null);

            // the view of the inbox (a MatDo with the field view): switched and back
            var inbox = ProjectService.Inbox()!;
            var before = inbox.View;
            var board = await ProjectService.SetViewAsync(inbox, before == ProjectViews.Board ? ProjectViews.Calendar : ProjectViews.Board);
            Assert.NotEqual(before, board.View);
            await ProjectService.SetViewAsync(board, ProjectViews.IsKnown(before) ? before : ProjectViews.List);
        }
        finally
        {
            if (TaskService.Find(task.Id) is { } left)
            {
                await TaskService.DeleteAsync(left);
            }
        }

        await LibraryService.PollAsync();
        Assert.Null(TaskService.Find(task.Id));
    }
}
