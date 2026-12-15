using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDo.Controls;
using MatDo.Core.Business;
using MatDo.Core.Models;
using MatDo.Dialogs;

namespace MatDo.Pages;

/// <summary>
/// The libraries of this computer (with the cloud: of every computer): a folder here, a share of the NAS that several computers open at the same time, a folder
/// the MatCloud keeps the same on every device, or a MatDo server. One is open; Öffnen switches.
/// </summary>
public sealed class LibrariesPage : UserControl
{
    private readonly PageFrame _frame = new(T("Listen", "Lists"), T("Wo deine Aufgaben liegen: ein Ordner, eine Freigabe der NAS, die MatCloud oder MatDo. Jeder Computer mit derselben Verbindung sieht dieselbe Ablage.",
        "Where your tasks live: a folder, a share on the NAS, MatCloud or MatDo. Every computer with the same connection sees the same storage."));
    private readonly EntryList<LibrarySummary> _list;
    private readonly Button _open = Ui.Button("folder-open", T("Öffnen", "Open"), "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", T("Neue Liste", "New list"));
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _scan = Ui.Button("refresh", T("Neu einlesen", "Rescan"));
    private readonly Button _openInMatDo = Ui.Button("external", T("In MatDo öffnen", "Open in MatDo"));
    private readonly Button _delete = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");

    public LibrariesPage()
    {
        _list = new EntryList<LibrarySummary>(T("Listen suchen", "Search lists"), T("Listen", "Lists"), LibraryService.Summaries,
            (summary, search) => EntryList<LibrarySummary>.Has(summary.Library.Name, search) || EntryList<LibrarySummary>.Has(summary.Library.Address, search), summary => summary.Library.Id);
        var kind = _list.Toolbar.AddChoice(T("Art", "Type"), [T("Alle Arten", "All types"), T("Ordner", "Folder"), T("Netzwerkfreigabe", "Network share"), "MatDo", "MatCloud"], 180);
        _list.Arrange = entries => (kind.SelectedIndex > 0 ? entries.Where(summary => (int)summary.Library.Kind == kind.SelectedIndex - 1) : entries)
            .OrderByDescending(summary => summary.IsCurrent).ThenBy(summary => summary.Library.Name, StringComparer.CurrentCultureIgnoreCase);
        _list.Table
            .AddColumn(T("Liste", "List"), "2*", Cell)
            .AddColumn(T("Ort", "Location"), "3*", summary => DataTable<LibrarySummary>.TextCell(summary.Library.Address, "Mat.TextMuted"))
            .AddColumn(T("Offen", "Open"), "110", summary => DataTable<LibrarySummary>.TextCell(summary.TaskCount >= 0 ? Formats.Count(summary.TaskCount) : "–"), alignRight: true)
            .AddColumn(T("Zustand", "State"), "200", summary => State(summary));
        _list.Table.EmptyText = T("Noch keine Liste – lege eine an.", "No list yet – add one.");
        _list.Table.ItemActivated += async (_, summary) => await OpenAsync(summary.Library);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _open.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary)
            {
                await OpenAsync(summary.Library);
            }
        };
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary)
            {
                Ui.MainOf(this)?.ShowLibraryForm(summary.Library.Id);
            }
        };
        _scan.Click += async (_, _) =>
        {
            try
            {
                var result = await LibraryService.ScanAsync();
                ShowMessage(result.HasChanges
                    ? F("Eingelesen: {0} neu, {1} geändert, {2} entfernt.", "Scanned: {0} new, {1} changed, {2} removed.", result.Added, result.Changed, result.Removed)
                    : T("Eingelesen – nichts hat sich geändert.", "Scanned – nothing has changed."), InfoSeverity.Success);
            }
            catch (BusinessException exception)
            {
                ShowMessage(exception.Message, InfoSeverity.Error);
            }

            Refresh();
        };
        _openInMatDo.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary && LibraryService.WebUrl(summary.Library) is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary && await LibraryForm.ConfirmDeleteAsync(this, summary.Library))
            {
                try
                {
                    LibraryService.Delete(summary.Library.Id);
                    ShowMessage(F("„{0}“ ist entfernt – ihre Dateien sind unberührt.", "“{0}” is removed – its files are untouched.", summary.Library.Name), InfoSeverity.Success);
                }
                catch (BusinessException exception)
                {
                    ShowMessage(exception.Message, InfoSeverity.Error);
                }

                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _add, _edit, _scan, _openInMatDo, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    internal DataTable<LibrarySummary> Table => _list.Table;

    internal Button OpenInMatDoButton => _openInMatDo;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private void Subscribe()
    {
        LibraryService.ListChanged += OnChanged;
        LibraryService.CurrentChanged += OnChanged;
        LibraryService.StatusChanged += OnStatus;
    }

    private void Unsubscribe()
    {
        LibraryService.ListChanged -= OnChanged;
        LibraryService.CurrentChanged -= OnChanged;
        LibraryService.StatusChanged -= OnStatus;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void OnStatus(object? sender, LibraryStatus status) => Ui.Post(() =>
    {
        if (status.State is LibraryState.Ready or LibraryState.Offline)
        {
            Refresh();
        }
    });

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        var locked = AccessPolicy.IsConfigurationLocked;
        _open.IsEnabled = chosen is { IsCurrent: false };
        _add.IsEnabled = !locked;
        _edit.IsEnabled = chosen is not null;
        _scan.IsEnabled = chosen is { IsCurrent: true } && LibraryService.Status.State is LibraryState.Ready or LibraryState.Offline;
        _openInMatDo.IsEnabled = chosen is not null && LibraryService.WebUrl(chosen.Library) is not null;
        _delete.IsEnabled = chosen is not null && !locked;
    }

    private async Task OpenAsync(Library library)
    {
        if (Ui.MainOf(this) is { } window)
        {
            await window.OpenLibraryAsync(library.Id);
        }
        else
        {
            await LibraryService.OpenAsync(library.Id);
        }

        Ui.MainOf(this)?.ShowToday();
    }

    private static Control Cell(LibrarySummary summary)
    {
        var tile = Ui.IconTile(LibraryForm.IconOf(summary.Library.Kind), 34, 17);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var name = new TextBlock { Text = summary.Library.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { Text = LibraryForm.KindName(summary.Library.Kind) + (summary.IsCurrent ? T(" · geöffnet", " · open") : ""), FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }

    private static Control State(LibrarySummary summary)
    {
        if (!summary.IsCurrent)
        {
            return DataTable<LibrarySummary>.TextCell(T("Nicht geöffnet", "Not open"), "Mat.TextMuted");
        }

        var status = LibraryService.Status;
        return status.State switch
        {
            LibraryState.Ready => new StatePill(T("Bereit", "Ready"), "check-circle", Tone.Success),
            LibraryState.Offline => new StatePill(T("Nicht erreichbar", "Unreachable"), "alert", Tone.Warning),
            LibraryState.Scanning => new StatePill(T("Liest ein …", "Scanning …"), "refresh", Tone.Accent),
            _ => new StatePill(T("Öffnet …", "Opening …"), "refresh", Tone.Accent),
        };
    }
}

