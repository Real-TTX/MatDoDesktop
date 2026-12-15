using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Models;
using MatDo.Dialogs;

namespace MatDo.Controls;

/// <summary>
/// The attachments of a task (docs/ATTACHMENTS.md) on its page: each file with its size and when it came – Öffnen, Speichern unter …, Entfernen –, below
/// Datei anhängen … and Einfügen. The task page hands it what is dropped on it or pasted with Strg+V / ⌘V. A list that takes no attachments (MatCloud,
/// MatDo) shows why; a read-only list shows the files without the buttons that change them.
/// </summary>
public sealed class AttachmentPanel : UserControl
{
    private readonly StackPanel _files = new() { Spacing = 8 };
    private readonly TextBlock _hint = Ui.Text("", "MatText.Muted");
    private readonly TextBlock _unavailable = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _choose = Ui.Button("paperclip", T("Datei anhängen …", "Attach file …"));
    private readonly Button _paste = Ui.Button("paste", T("Einfügen", "Paste"));
    private readonly StackPanel _actions;
    private TaskItem _task = new();
    private int _version;

    public AttachmentPanel()
    {
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.Text = F("Ziehe Dateien auf diese Seite, füge sie mit {0}+V ein oder wähle sie aus. Höchstens {1} je Datei, keine Programme.",
            "Drop files on this page, paste them with {0}+V or choose them. At most {1} per file, no programs.", Ui.CommandKey.Name, Format.Bytes(AttachmentRules.MaxBytes));
        _choose.Click += async (_, _) => await ChooseAsync();
        _paste.Click += async (_, _) => await PasteAsync();
        _actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _choose, _paste } };
        Content = new StackPanel { Spacing = 14, Children = { _hint, _unavailable, _files, _actions } };
    }

    /// <summary>Where messages go (the info bar of the page).</summary>
    public InfoBar? Message { get; set; }

    /// <summary>The number of attachments changed (the tab's header counts them).</summary>
    public event EventHandler<int>? CountChanged;

    internal Button ChooseButton => _choose;

    internal Button PasteButton => _paste;

    internal IReadOnlyList<AttachedFile> Shown { get; private set; } = [];

    /// <summary>True when files can be attached to the task now (a saved task, a list that takes them and can be written).</summary>
    public bool CanAttach => _task.Id.Length > 0 && AttachmentService.UnavailableReason is null && LibraryService.CanWrite;

    /// <summary>Shows the attachments of a task.</summary>
    public Task LoadAsync(TaskItem task)
    {
        _task = task;
        return RefreshAsync();
    }

    /// <summary>Reads the attachments again (another computer may have added one).</summary>
    public async Task RefreshAsync()
    {
        var version = ++_version;
        var reason = AttachmentService.UnavailableReason;
        _unavailable.Text = reason ?? "";
        _unavailable.IsVisible = reason is not null;
        _hint.IsVisible = _actions.IsVisible = reason is null;
        _choose.IsEnabled = _paste.IsEnabled = CanAttach;
        var attachments = await AttachmentService.ListAsync(_task);
        if (version != _version)
        {
            return;
        }

        Shown = attachments;
        _files.Children.Clear();
        foreach (var attachment in attachments)
        {
            _files.Children.Add(Row(attachment));
        }

        if (attachments.Count == 0 && reason is null)
        {
            _files.Children.Add(Ui.Text(T("Noch kein Anhang.", "No attachment yet."), "MatText.Muted"));
        }

        CountChanged?.Invoke(this, attachments.Count);
    }

    /// <summary>Attaches files of this computer (chosen, dropped, pasted) and says what happened.</summary>
    public async Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        AttachResult? result = null;
        if (!await PageActions.RunAsync(Message ?? new InfoBar(), async () => result = await AttachmentService.AddFilesAsync(TaskService.Find(_task.Id) ?? _task, paths)) || result is null)
        {
            return;
        }

        await RefreshAsync();
        Report(result);
    }

    /// <summary>Pastes what the clipboard holds: files copied in Explorer / Finder, or a picture (a screenshot). False when there is neither.</summary>
    public async Task<bool> PasteAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return false;
        }

        if (await clipboard.TryGetFilesAsync() is { Length: > 0 } items)
        {
            await AddFilesAsync([.. items.Select(item => item.TryGetLocalPath()).OfType<string>()]);
            return true;
        }

        if (await clipboard.TryGetBitmapAsync() is { } bitmap)
        {
            using var png = new MemoryStream();
            using (bitmap)
            {
                bitmap.Save(png);
            }

            if (await PageActions.RunAsync(Message ?? new InfoBar(), () => AttachmentService.AddPictureAsync(TaskService.Find(_task.Id) ?? _task, png.ToArray())))
            {
                await RefreshAsync();
                Message?.Show(T("Bild aus der Zwischenablage angehängt.", "Picture from the clipboard attached."), InfoSeverity.Success);
            }

            return true;
        }

        Message?.Show(T("In der Zwischenablage liegt keine Datei und kein Bild.", "The clipboard holds no file and no picture."), InfoSeverity.Info);
        return false;
    }

    /// <summary>The paths of the files a drag carries (empty when it carries none).</summary>
    public static IReadOnlyList<string> FilesOf(IDataTransfer data) =>
        data.TryGetFiles() is { } items ? [.. items.Select(item => item.TryGetLocalPath()).OfType<string>()] : [];

    private void Report(AttachResult result)
    {
        if (Message is null)
        {
            return;
        }

        var added = result.Added.Count == 1 ? F("„{0}“ angehängt.", "“{0}” attached.", result.Added[0].Name) : F("{0} Dateien angehängt.", "{0} files attached.", result.Added.Count);
        if (result.Refused.Count == 0)
        {
            Message.Show(added, InfoSeverity.Success);
            return;
        }

        var refused = string.Join(" ", result.Refused.Select(file => F("„{0}“: {1}", "“{0}”: {1}", file.Name, file.Reason)));
        Message.Show(result.Added.Count == 0 ? refused : $"{added} {refused}", InfoSeverity.Warning);
    }

    private Control Row(AttachedFile attachment)
    {
        var writable = CanAttach;
        var isProgram = AttachmentRules.IsProgram(attachment.Name);
        var open = IconButton("external", T("Öffnen", "Open"));
        open.IsEnabled = !isProgram;
        open.Click += async (_, _) => await PageActions.RunAsync(Message ?? new InfoBar(), () => AttachmentService.OpenAsync(attachment));
        var save = IconButton("download", T("Speichern unter …", "Save as …"));
        save.Click += async (_, _) => await SaveAsAsync(attachment);
        var remove = IconButton("trash", T("Entfernen", "Remove"));
        remove.IsEnabled = writable && attachment.CanRemove;
        remove.Click += async (_, _) => await RemoveAsync(attachment);
        var details = $"{Format.Bytes(attachment.Size)}{(attachment.AddedBy is { Length: > 0 } by ? $" · {by}" : "")} · {Formats.When(attachment.AddedAt)}" + (isProgram ? T(" · ein Programm: nur speichern", " · a program: save only") : "");
        var name = new TextBlock { Text = attachment.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold };
        ToolTip.SetTip(name, attachment.Name);
        var row = new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { open, save, remove } }, Dock.Right),
                Ui.Docked(new MatIcon { Icon = IsPicture(attachment.Name) ? "image" : "file", Size = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center }, Dock.Left),
                new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { name, Ui.Text(details, "MatText.Muted", MatTokens.Type.FsXs) } },
            },
        };
        AutomationProperties.SetName(row, attachment.Name);
        var card = Ui.Card(row, new Thickness(14, 10));
        card.DoubleTapped += async (_, _) =>
        {
            if (!isProgram)
            {
                await PageActions.RunAsync(Message ?? new InfoBar(), () => AttachmentService.OpenAsync(attachment));
            }
        };
        return card;
    }

    private static Button IconButton(string icon, string name)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 16 }, Padding = new Thickness(6) }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static bool IsPicture(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".heic" or ".bmp" or ".tif" or ".tiff" or ".svg";

    private async Task ChooseAsync()
    {
        var paths = await FilePicker.OpenAsync(this, T("Dateien anhängen", "Attach files"), T("Alle Dateien", "All files"), [""], allowMultiple: true);
        await AddFilesAsync(paths);
    }

    private async Task SaveAsAsync(AttachedFile attachment)
    {
        var extension = Path.GetExtension(attachment.Name);
        var typeName = extension.Length > 1 ? F("{0}-Datei", "{0} file", extension[1..].ToUpper(CultureInfo.CurrentCulture)) : T("Datei", "File");
        if (await FilePicker.SaveAsync(this, T("Anhang speichern", "Save attachment"), attachment.Name, typeName, extension) is { } target)
        {
            await PageActions.RunAsync(Message ?? new InfoBar(), () => AttachmentService.SaveCopyAsync(attachment, target), F("„{0}“ gespeichert.", "“{0}” saved.", Path.GetFileName(target)));
        }
    }

    private async Task RemoveAsync(AttachedFile attachment)
    {
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ entfernen?", "Remove “{0}”?", attachment.Name),
                T("Der Anhang kommt in den Papierkorb der Liste.", "The attachment goes to the list’s trash."), T("Entfernen", "Remove"), isDestructive: true)
            && await PageActions.RunAsync(Message ?? new InfoBar(), () => AttachmentService.RemoveAsync(attachment)))
        {
            await RefreshAsync();
        }
    }
}
