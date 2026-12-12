using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Tests;

/// <summary>
/// A MatDo list against <see cref="FakeMatDo"/> (docs/MATDO-API.md): the sign-in in the browser, the change feed (full, incremental, deleted, full again),
/// changes that send only their fields, the server's quick add and check-offs, the offline queue with its clientId, teams, 401 signs the list out.
/// </summary>
public sealed class MatDoTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatDo _server = new();

    public MatDoTests()
    {
        MatDoClient.HandlerForTests = () => _server;
    }

    public void Dispose() => _data.Dispose();

    private async Task<Library> OpenAsync()
    {
        var library = LibraryService.Save(new LibraryInput { Name = "Firma", Kind = LibraryKind.MatDo, ServerUrl = FakeMatDo.Server, Token = _server.IssueToken(), AccountName = "Anna" });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return library;
    }

    [Fact]
    public async Task This_computer_signs_in_in_the_browser()
    {
        var start = await LibraryService.StartMatDoSignInAsync(FakeMatDo.Server);
        Assert.StartsWith($"{FakeMatDo.Server}/Account/Apps/Link?code=", start.VerificationUrl, StringComparison.Ordinal);
        var waiting = LibraryService.WaitForMatDoSignInAsync(FakeMatDo.Server, start);
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);
        _server.Approve(start.UserCode);
        var token = await waiting;
        Assert.StartsWith("mdo_", token.Token, StringComparison.Ordinal);
        Assert.Equal("Anna", token.AccountName);

        var library = LibraryService.Save(new LibraryInput { Name = "Firma", Kind = LibraryKind.MatDo, ServerUrl = FakeMatDo.Server + "/", Token = token.Token, AccountName = "Anna" });
        Assert.True(library.HasSecret);
        Assert.Equal(FakeMatDo.Server, library.ServerUrl);

        // denied, and a MatDo without the app API
        var denied = await LibraryService.StartMatDoSignInAsync(FakeMatDo.Server);
        _server.Deny(denied.UserCode);
        await Assert.ThrowsAsync<BusinessException>(() => LibraryService.WaitForMatDoSignInAsync(FakeMatDo.Server, denied));
        _server.WithoutAppApi = true;
        var old = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.StartMatDoSignInAsync(FakeMatDo.Server));
        Assert.Contains("Update", old.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_change_feed_is_full_then_incremental_with_deletions_and_full_again()
    {
        var gone = _server.AddElsewhere("Wird gelöscht");
        var kept = _server.AddElsewhere("Bleibt", due: AppClock.Today);
        await OpenAsync();
        Assert.Equal(2, TaskService.All().Count);
        Assert.Equal("Eingang", ProjectService.NameOf(ProjectService.Inbox()!));
        Assert.Contains("GET changes", _server.Requests);

        _server.DeleteElsewhere(gone.Id);
        _server.ChangeElsewhere(kept.Id, task => task with { Content = "Bleibt, geändert" });
        var added = _server.AddElsewhere("Neu vom Telefon");
        Assert.True(await LibraryService.PollAsync());
        Assert.Null(TaskService.Find(gone.Id));
        Assert.Equal("Bleibt, geändert", TaskService.Find(kept.Id)!.Content);
        Assert.NotNull(TaskService.Find(added.Id));
        Assert.Contains(_server.Requests, request => request.StartsWith("GET changes", StringComparison.Ordinal));

        // a team shared a project: everything again
        var team = _server.AddTeamProject("Familie");
        _server.ChangeVisibleProjects();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal("Familie", ProjectService.Find(team.Id)!.TeamName);
        var members = await TaskService.MembersAsync(team.Id);
        Assert.Equal(["Anna", "Ben"], members.Select(member => member.Name));
        Assert.Empty(await TaskService.MembersAsync(ProjectService.Inbox()!.Id));
    }

    [Fact]
    public async Task A_change_sends_only_its_fields_and_the_server_checks_off()
    {
        var task = _server.AddElsewhere("Angebot", due: AppClock.Today);
        await OpenAsync();
        var mine = TaskService.Find(task.Id)!;

        // someone changes the description in MatDo meanwhile; this computer changes the priority
        _server.ChangeElsewhere(task.Id, item => item with { Description = "aus MatDo" });
        var saved = await TaskService.SaveAsync(mine with { Priority = 1 }, mine);
        Assert.Equal(["priority"], _server.Patches.Single().Select(pair => pair.Key));
        Assert.Equal(1, saved.Priority);
        Assert.Equal("aus MatDo", saved.Description);

        var cleared = await TaskService.SaveAsync(saved with { DueDate = null }, saved);
        Assert.True(_server.Patches[^1].ContainsKey("dueDate"));
        Assert.Null(cleared.DueDate);

        var repeating = await TaskService.SaveAsync(TaskService.New() with { Content = "Wochenbericht", DueDate = AppClock.Today, Recurrence = "w:1" }, null);
        var moved = await TaskService.CompleteAsync(repeating);
        Assert.Contains($"POST tasks/{repeating.Id}/complete", _server.Requests);
        Assert.Equal(AppClock.Today.AddDays(7), moved.DueDate);
        var back = await TaskService.ReopenAsync(moved);
        Assert.Equal(AppClock.Today, back.DueDate);

        var commented = await TaskService.AddCommentAsync(back, "Erledigt bis Freitag");
        Assert.Equal("Erledigt bis Freitag", commented.Comments.Single().Text);
        await TaskService.DeleteAsync(commented);
        Assert.Null(TaskService.Find(commented.Id));
        Assert.False(_server.Tasks.ContainsKey(commented.Id));
    }

    [Fact]
    public async Task The_quick_add_and_the_marks_come_from_the_server()
    {
        await OpenAsync();
        var preview = await QuickAddService.PreviewAsync("Milch morgen p1");
        Assert.Contains("POST parse", _server.Requests);
        Assert.Equal(1, preview.Priority);
        Assert.Contains(preview.Marks, mark => mark.Kind == MatDo.Domain.Parsing.TokenKind.Date);

        var task = await QuickAddService.AddAsync("Milch morgen p1");
        Assert.Contains("POST tasks/quick", _server.Requests);
        Assert.Equal("Milch", task.Content);
        Assert.Equal(AppClock.Today.AddDays(1), task.DueDate);

        var project = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus", Color = "#299438" }, null);
        project = await ProjectService.AddSectionAsync(project, "Garten");
        Assert.Equal("Garten", _server.Projects[project.Id].Sections.Single().Name);
        var label = await LabelService.SaveAsync(LabelService.New() with { Name = "wichtig" }, null);
        Assert.True(_server.Labels.ContainsKey(label.Id));
        await Assert.ThrowsAsync<BusinessException>(() => KeywordService.SaveAsync(new Dictionary<MatDo.Domain.Parsing.KeywordKind, string>()));
    }

    [Fact]
    public async Task Offline_changes_wait_in_a_queue_and_a_retry_never_makes_a_task_twice()
    {
        var existing = _server.AddElsewhere("Rasen mähen", due: AppClock.Today);
        await OpenAsync();
        _server.IsOffline = true;

        var made = await TaskService.SaveAsync(TaskService.New() with { Content = "Offline notiert" }, null);
        Assert.StartsWith("local-", made.Id, StringComparison.Ordinal);
        var renamed = await TaskService.SaveAsync(made with { Priority = 2 }, made);
        await TaskService.CompleteAsync(TaskService.Find(existing.Id)!);
        Assert.True(TaskService.Find(existing.Id)!.IsCompleted);
        Assert.NotNull(TaskService.Find(renamed.Id));

        _server.IsOffline = false;
        Assert.True(await LibraryService.PollAsync());
        var sent = _server.Tasks.Values.Single(task => task.Content == "Offline notiert");
        Assert.Equal(2, sent.Priority);
        Assert.True(_server.Tasks[existing.Id].IsCompleted);
        Assert.Null(TaskService.Find(made.Id));
        Assert.Equal(2, TaskService.Find(sent.Id)!.Priority);

        // the same clientId again (a retry after a lost answer) gives the same task
        var count = _server.Tasks.Count;
        using var client = MatDoClient.Create(FakeMatDo.Server, _server.IssueToken());
        var body = new System.Text.Json.Nodes.JsonObject { ["content"] = "Doppelt?", ["clientId"] = "c-1" };
        var first = await client.SendForAnswerAsync(HttpMethod.Post, "tasks", body, CancellationToken.None);
        var second = await client.SendForAnswerAsync(HttpMethod.Post, "tasks", body, CancellationToken.None);
        Assert.Equal(first!.Value.GetProperty("id").GetString(), second!.Value.GetProperty("id").GetString());
        Assert.Equal(count + 1, _server.Tasks.Count);
    }

    [Fact]
    public async Task A_token_MatDo_no_longer_knows_signs_the_list_out()
    {
        await OpenAsync();
        _server.RevokeAll();
        await Assert.ThrowsAnyAsync<Exception>(() => LibraryService.PollAsync());
        Assert.False(LibraryService.CanWrite);
        Assert.Contains("nicht mehr", LibraryService.ReadOnlyReason, StringComparison.Ordinal);
        Assert.Equal(LibraryState.Offline, LibraryService.Status.State);
        await Assert.ThrowsAsync<BusinessException>(() => TestData.TaskAsync("geht nicht"));
    }

    [Fact]
    public void The_web_ui_of_a_MatDo_list()
    {
        var library = new Library { Kind = LibraryKind.MatDo, ServerUrl = FakeMatDo.Server };
        Assert.Equal(FakeMatDo.Server + "/", LibraryService.WebUrl(library));
        Assert.Null(LibraryService.WebUrl(new Library { Kind = LibraryKind.Folder, FolderPath = "C:\\x" }));
    }

    [Fact]
    public async Task The_view_of_a_project_goes_to_MatDo_as_its_one_field_and_comes_back_in_the_feed()
    {
        await OpenAsync();
        var project = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Umzug", Color = "#299438" }, null);
        _server.Requests.Clear();
        var saved = await ProjectService.SetViewAsync(project, ProjectViews.Board);
        Assert.Equal(ProjectViews.Board, saved.View);
        Assert.Equal([$"PATCH projects/{project.Id}"], _server.Requests.Where(request => request.StartsWith("PATCH", StringComparison.Ordinal)));
        Assert.Equal(ProjectViews.Board, _server.Projects[project.Id].View);

        // another device switched it to the calendar: the feed brings it
        _server.Projects[project.Id] = _server.Projects[project.Id] with { View = ProjectViews.Calendar, Revision = _server.Projects[project.Id].Revision + 1000 };
        await LibraryService.ScanAsync();
        Assert.Equal(ProjectViews.Calendar, ProjectService.Find(project.Id)!.View);
    }
}
