using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixDo.Controls;
using ThixDo.Core.Business;
using ThixDo.Core.Models;
using ThixDo.Dialogs;

namespace ThixDo.Pages;

/// <summary>
/// The libraries of this computer (with the cloud: of every computer): a folder here, a share of the NAS that several computers open at the same time, a folder
/// the ThixCloud keeps the same on every device, or a MatDo server. One is open; Öffnen switches.
/// </summary>
public sealed class LibrariesPage : UserControl
{
    private readonly PageFrame _frame = new("Listen", "Wo deine Aufgaben liegen: ein Ordner, eine Freigabe der NAS, die ThixCloud oder MatDo. Jeder Computer mit derselben Verbindung sieht dieselbe Ablage.");
    private readonly EntryList<LibrarySummary> _list;
    private readonly Button _open = Ui.Button("folder-open", "Öffnen", "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", "Neue Liste");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _scan = Ui.Button("refresh", "Neu einlesen");
    private readonly Button _openInMatDo = Ui.Button("external", "In MatDo öffnen");
    private readonly Button _delete = Ui.Button("trash", "Entfernen", "MatButton.Danger");

    public LibrariesPage()
    {
        _list = new EntryList<LibrarySummary>("Listen suchen", "Listen", LibraryService.Summaries,
            (summary, search) => EntryList<LibrarySummary>.Has(summary.Library.Name, search) || EntryList<LibrarySummary>.Has(summary.Library.Address, search), summary => summary.Library.Id);
        var kind = _list.Toolbar.AddChoice("Art", ["Alle Arten", "Ordner", "Netzwerkfreigabe", "MatDo", "ThixCloud"], 180);
        _list.Arrange = entries => (kind.SelectedIndex > 0 ? entries.Where(summary => (int)summary.Library.Kind == kind.SelectedIndex - 1) : entries)
            .OrderByDescending(summary => summary.IsCurrent).ThenBy(summary => summary.Library.Name, StringComparer.CurrentCultureIgnoreCase);
        _list.Table
            .AddColumn("Liste", "2*", Cell)
            .AddColumn("Ort", "3*", summary => DataTable<LibrarySummary>.TextCell(summary.Library.Address, "Mat.TextMuted"))
            .AddColumn("Offen", "110", summary => DataTable<LibrarySummary>.TextCell(summary.TaskCount >= 0 ? Formats.Count(summary.TaskCount) : "–"), alignRight: true)
            .AddColumn("Zustand", "200", summary => State(summary));
        _list.Table.EmptyText = "Noch keine Liste – lege eine an.";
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
                ShowMessage(result.HasChanges ? $"Eingelesen: {result.Added} neu, {result.Changed} geändert, {result.Removed} entfernt." : "Eingelesen – nichts hat sich geändert.", InfoSeverity.Success);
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
                    ShowMessage($"„{summary.Library.Name}“ ist entfernt – ihre Dateien sind unberührt.", InfoSeverity.Success);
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
        var line = new TextBlock { Text = LibraryForm.KindName(summary.Library.Kind) + (summary.IsCurrent ? " · geöffnet" : ""), FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }

    private static Control State(LibrarySummary summary)
    {
        if (!summary.IsCurrent)
        {
            return DataTable<LibrarySummary>.TextCell("Nicht geöffnet", "Mat.TextMuted");
        }

        var status = LibraryService.Status;
        return status.State switch
        {
            LibraryState.Ready => new StatePill("Bereit", "check-circle", Tone.Success),
            LibraryState.Offline => new StatePill("Nicht erreichbar", "alert", Tone.Warning),
            LibraryState.Scanning => new StatePill("Liest ein …", "refresh", Tone.Accent),
            _ => new StatePill("Öffnet …", "refresh", Tone.Accent),
        };
    }
}

