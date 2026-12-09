using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ThixDo.Dialogs;

/// <summary>The file dialogs of the system (Explorer, Finder): a PDF or an export to save, receipts and a logo to open.</summary>
internal static class FilePicker
{
    /// <summary>Tests answer instead of the save dialog (title, suggested name → path; null: cancelled).</summary>
    internal static Func<string, string, string?>? SaveAnswerForTests { get; set; }

    /// <summary>Tests answer instead of the open dialog (title → paths; empty: cancelled).</summary>
    internal static Func<string, IReadOnlyList<string>>? OpenAnswerForTests { get; set; }

    public static async Task<string?> SaveAsync(Control owner, string title, string suggestedName, string typeName, string extension, string? startFolder = null)
    {
        if (SaveAnswerForTests is { } answer)
        {
            return answer(title, suggestedName);
        }

        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanSave: true } storage)
        {
            return null;
        }

        var start = !string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder) ? await storage.TryGetFolderFromPathAsync(startFolder) : null;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            SuggestedStartLocation = start,
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = [$"*{extension}"] }],
        });
        return file?.TryGetLocalPath();
    }

    public static async Task<IReadOnlyList<string>> OpenAsync(Control owner, string title, string typeName, IReadOnlyList<string> extensions, bool allowMultiple)
    {
        if (OpenAnswerForTests is { } answer)
        {
            return answer(title);
        }

        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanOpen: true } storage)
        {
            return [];
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = allowMultiple,
            FileTypeFilter = [new FilePickerFileType(typeName) { Patterns = [.. extensions.Select(extension => $"*{extension}")] }],
        });
        return [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];
    }
}
