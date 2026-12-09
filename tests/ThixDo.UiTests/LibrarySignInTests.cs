using Avalonia.Headless.XUnit;
using ThixDo.Core.Business;
using ThixDo.Core.Models;
using ThixDo.Core.Sources;
using ThixDo.Tests;

namespace ThixDo.UiTests;

/// <summary>
/// A MatDo list is set up by signing this computer in in the browser: the form shows the code, opens MatDo's page and takes the token it gets (against
/// <see cref="FakeMatDo"/>); „In MatDo öffnen“ of the list and the form opens MatDo's web UI; a signed-out MatDo list says so.
/// </summary>
public sealed class LibrarySignInTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatDo _server = new();

    public LibrarySignInTests()
    {
        MatDoClient.HandlerForTests = () => _server;
        LibraryService.SignInPollInterval = TimeSpan.FromMilliseconds(20);
    }

    public void Dispose()
    {
        LibraryService.SignInPollInterval = null;
        _data.Dispose();
    }

    [AvaloniaFact]
    public async Task The_matdo_form_signs_in_in_the_browser_without_a_key()
    {
        var window = await TestData.WindowAsync();
        window.ShowLibraryForm(null);
        var form = window.LibraryForm;
        form.KindCards.SelectedKey = "matdo";
        form.Tabs.SelectedIndex = 1;
        await TestData.SettleAsync();
        Assert.True(form.SignInButton.IsEffectivelyVisible);
        Assert.False(form.CodeCard.IsVisible);

        form.ServerUrlBox.Text = FakeMatDo.Server;
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.CodeCard.IsVisible && form.CodeText.Text == "WXYZ-0001", "the code is shown");
        Assert.False(form.SignInButton.IsEnabled);
        Assert.Contains($"{FakeMatDo.Server}/Account/Apps/Link?code=WXYZ-0001", _data.Opened);

        _server.Approve("WXYZ-0001");
        await TestData.UntilAsync(() => !form.CodeCard.IsVisible && form.SignInButton.IsEnabled, "the sign-in is done", () => form.AccountText.Text ?? "");
        Assert.StartsWith("Angemeldet als Anna", form.AccountText.Text);
        Assert.Equal("MatDo", form.NameBox.Text);

        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => LibraryService.List().Any(library => library is { Kind: LibraryKind.MatDo, HasSecret: true }), "the MatDo list is saved");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_matdo_list_opens_in_matdo_and_says_when_it_is_signed_out()
    {
        var folder = Path.Combine(_data.Folder, "Privat");
        Directory.CreateDirectory(folder);
        var local = LibraryService.Save(new LibraryInput { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = folder });
        var matDo = LibraryService.Save(new LibraryInput { Name = "Firma", Kind = LibraryKind.MatDo, ServerUrl = FakeMatDo.Server + "/", Token = _server.IssueToken() });
        _server.AddElsewhere("Angebot schreiben", due: Core.Infrastructure.AppClock.Today);
        var window = await TestData.WindowAsync();
        window.ShowLibraries();
        await TestData.SettleAsync();
        var page = window.LibrariesPage;
        page.Table.SelectedItem = page.Table.List.Items.Cast<LibrarySummary>().First(summary => summary.Library.Id == local.Id);
        await TestData.SettleAsync();
        Assert.False(page.OpenInMatDoButton.IsEnabled);
        page.Table.SelectedItem = page.Table.List.Items.Cast<LibrarySummary>().First(summary => summary.Library.Id == matDo.Id);
        await TestData.SettleAsync();
        Assert.True(page.OpenInMatDoButton.IsEnabled);
        WindowTests.Click(page.OpenInMatDoButton);
        Assert.Equal(FakeMatDo.Server + "/", Assert.Single(_data.Opened));

        // the MatDo list open: its tasks, then MatDo forgets this computer
        await window.OpenLibraryAsync(matDo.Id);
        await LibraryService.ScanAsync();
        window.ShowToday();
        await TestData.UntilAsync(() => window.TasksPage.List.Rows.Any(row => row.Task.Content == "Angebot schreiben"), "MatDo's task is shown");
        var task = window.TasksPage.List.Rows[0].Task;
        window.ShowTaskForm(task.Id);
        await TestData.SettleAsync();
        Assert.True(window.TaskForm.OpenInMatDoButton.IsVisible);
        WindowTests.Click(window.TaskForm.OpenInMatDoButton);
        Assert.Equal($"{FakeMatDo.Server}/Tasks/Edit?id={task.Id}", _data.Opened[^1]);
        window.GoBack();

        _server.RevokeAll();
        await Assert.ThrowsAnyAsync<Exception>(() => LibraryService.PollAsync());
        await TestData.SettleAsync();
        window.ShowToday();
        await TestData.SettleAsync();
        Assert.Contains("nicht mehr", window.LibraryStateText.Text, StringComparison.Ordinal);
        Assert.False(window.TasksPage.QuickAdd.IsEnabled);
        WindowTests.Close(window);
    }
}
