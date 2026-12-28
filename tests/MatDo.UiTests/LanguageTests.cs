using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Dialogs;
using MatDo.Pages;

namespace MatDo.UiTests;

/// <summary>The tests that switch the language of the process run alone: every other test reads the German texts.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public sealed class LanguageCollection;

/// <summary>
/// MatDo in English (MatDesign docs/LANGUAGES.md, section 6): every page, tab and form of the main window and the quick add window, opened with the sample list made in English,
/// shows no German text: no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears: the text of a text block, the content and
/// header of a control, a watermark, a tooltip, the name for a screen reader, the title, description, label and hint of MatDesktop's rows and fields.
/// </summary>
[Collection(nameof(LanguageCollection))]
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    /// <summary>Parts of a text that are German on purpose: the real names of the folders and files of a list on the disk (data, the same on every computer).</summary>
    private static readonly string[] AllowedParts = ["Projekte, Aufgaben, Erledigt, Labels", "Einstellungen.json"];

    private static bool IsGerman(string text) =>
        !Allowed.Contains(text) && GermanWord().IsMatch(AllowedParts.Aggregate(text, (rest, part) => rest.Replace(part, "", StringComparison.Ordinal)));

    private readonly TestData _data = new();

    public LanguageTests() => App.ApplyLanguage("en");

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|jeden|jede|Aufgabe|Aufgaben|Unteraufgaben?|Liste|Listen|Einstellungen|Projekt|Projekte|Abschnitt|Heute|Morgen|Eingang|Erledigt|Speichern|Zurück|Abbrechen|Ordner|Datei|Woche|Monat|Uhr|Strg|Neu|Kommentare?|Verlauf|Frist|Erinnerung|Anmelden|Trennen|Verbindungen?)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public async Task Every_page_of_the_main_window_and_the_quick_add_window_speak_english()
    {
        Assert.False(MatLanguage.IsGerman);
        await _data.OpenSampleAsync();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var window = await TestData.WindowAsync();

        async Task Look(string where, int rounds = 2)
        {
            await TestData.SettleAsync(rounds);
            foreach (var text in TextsOf(window))
            {
                if (IsGerman(text))
                {
                    found.Add($"{where}: {text}");
                }
            }
        }

        window.ShowInbox();
        await Look("Inbox");
        window.ShowToday();
        await Look("Today");
        window.ShowUpcoming();
        await Look("Upcoming");
        window.ShowProject(ProjectService.List().First(project => !project.IsInbox).Id);
        await Look("Project");
        foreach (var view in new[] { ProjectViews.Board, ProjectViews.Calendar, ProjectViews.List })
        {
            await window.TasksPage.SetViewAsync(view);
            await Look($"Project as {view}");
        }

        window.ShowTaskForm(TaskService.Open().First(task => task.Comments.Count > 0).Id);
        for (var tab = 0; tab < window.TaskForm.Tabs.ItemCount; tab++)
        {
            window.TaskForm.Tabs.SelectedIndex = tab;
            await Look($"Task, tab {tab}");
        }

        window.ShowTaskForm(null);
        await Look("New task");
        window.ShowFilters();
        await Look("Filters");
        window.ShowLabel(LabelService.List()[0].Id);
        await Look("Label");
        window.ShowCompleted();
        await Look("Completed");
        window.ShowProjects();
        await Look("Projects");
        window.ShowProjectForm(ProjectService.List().First(project => !project.IsInbox).Id);
        await Look("Project form");
        window.ShowLabels();
        await Look("Labels");
        window.ShowLabelForm(null);
        await Look("Label form");
        window.ShowLibraries();
        await Look("Lists");
        window.ShowLibraryForm(null);
        await Look("List form");
        foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.LibraryTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
        {
            window.ShowSettings(tab);
            await Look($"Settings, {tab}");
        }

        window.ShowAbout();
        await Look("About");

        var quickAdd = QuickAddWindow.Open();
        await TestData.SettleAsync();
        foreach (var text in TextsOf(quickAdd))
        {
            if (IsGerman(text))
            {
                found.Add($"Quick add window: {text}");
            }
        }

        quickAdd.Close();
        window.Close();
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now (the visible visual tree, and the logical tree for what is not drawn yet, like a tab's header).</summary>
    private static IEnumerable<string> TextsOf(Window window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
