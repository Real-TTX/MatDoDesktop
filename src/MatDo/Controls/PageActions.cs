using MatDo.Core.Models;
using MatDo.Core.Platform;

namespace MatDo.Controls;

/// <summary>
/// Runs what a person started on a page and tells the outcome there: a <see cref="BusinessException"/> at its field (or in the message bar), a share or server
/// that cannot be reached and a file that cannot be written in words – never a crash, never a desktop notification for what the person did (TRAY-04).
/// </summary>
internal static class PageActions
{
    public static async Task<bool> RunAsync(InfoBar message, Func<Task> action, string? success = null, FormFields? fields = null)
    {
        fields?.Clear();
        message.Hide();
        try
        {
            await action();
            if (success is not null)
            {
                message.Show(success, InfoSeverity.Success);
            }

            return true;
        }
        catch (BusinessException exception)
        {
            if (fields?.ShowError(exception.Field, exception.Message) != true)
            {
                message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        catch (StorageException exception)
        {
            message.Show(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            message.Show(F("Das ging nicht: {0}", "That didn’t work: {0}", exception.Message), InfoSeverity.Error);
        }

        return false;
    }

    /// <summary>Writes a file (a PDF, an XML) to a temporary place and opens it with the program of the system.</summary>
    public static async Task OpenBytesAsync(byte[] bytes, string fileName)
    {
        var folder = Path.Combine(Path.GetTempPath(), "MatDo");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, fileName);
        await File.WriteAllBytesAsync(file, bytes);
        Ui.OpenExternal(file);
    }
}
