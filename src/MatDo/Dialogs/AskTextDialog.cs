using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using MatDo.Controls;

namespace MatDo.Dialogs;

/// <summary>A question with a line of text to give (the reason of a cancellation). Null when it was cancelled; the text (perhaps empty) when confirmed.</summary>
internal sealed class AskTextDialog : MatWindow
{
    private readonly TextBox _text = new();
    private string? _answer;

    private AskTextDialog(string title, string message, string label, string confirmText, bool isDestructive)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_text, label);
        var confirm = new Button
        {
            Content = new IconLabel { Icon = isDestructive ? "x-circle" : "check", Text = confirmText },
            Theme = Ui.Theme(isDestructive ? "MatButton.Danger" : "MatButton.Primary"),
        };
        confirm.Click += (_, _) => Answer(_text.Text ?? "");
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();
        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) }.Themed("MatText.Muted");
        var field = new MatFormField { Label = label, Content = _text, Margin = new Thickness(0, 0, 0, 18) };
        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, text, field, new ActionBar { Children = { confirm, cancel } } } };
        Opened += (_, _) =>
        {
            Current = this;
            _text.Focus();
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The question shown now (tests answer it).</summary>
    internal static AskTextDialog? Current { get; private set; }

    /// <summary>Answers as the buttons would (null: cancelled) (tests).</summary>
    internal void Answer(string? text)
    {
        _answer = text;
        Close();
    }

    public static async Task<string?> AskAsync(Window? owner, string title, string message, string label, string confirmText, bool isDestructive = false)
    {
        var dialog = new AskTextDialog(title, message, label, confirmText, isDestructive);
        if (owner is { IsVisible: true })
        {
            await dialog.ShowDialog(owner);
        }
        else
        {
            var closed = new TaskCompletionSource();
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
            await closed.Task;
        }

        return dialog._answer;
    }
}
