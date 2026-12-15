using MatDo.Core.Models;

namespace MatDo.Core.Business;

/// <summary>The projects of the open list with their sections; the inbox ("Eingang") is a project of its own kind.</summary>
public static class ProjectService
{
    public const int MaxNameLength = 120;

    public static IReadOnlyList<TaskProject> All() => LibraryService.Session?.Index.All<TaskProject>() ?? [];

    public static TaskProject? Find(string? id) => id is null ? null : LibraryService.Session?.Index.Find<TaskProject>(id);

    /// <summary>The inbox of the list: <c>inbox</c> in a folder or cloud list (docs/FORMAT.md), MatDo's own in a MatDo list.</summary>
    public static TaskProject? Inbox() => All().Where(project => project.IsInbox).OrderBy(project => project.Id != Sources.FolderSource.InboxId).ThenBy(project => project.Id, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>The projects of the menu: not the inbox, not archived; favourites first, then in their order.</summary>
    public static IReadOnlyList<TaskProject> List(bool archived = false)
        => [.. All().Where(project => !project.IsInbox && project.IsArchived == archived)
            .OrderByDescending(project => project.IsFavorite).ThenBy(project => project.SortOrder).ThenBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Every project a task can go to (the inbox first).</summary>
    public static IReadOnlyList<TaskProject> Targets() => [.. (Inbox() is { } inbox ? new[] { inbox } : []), .. List()];

    public static string NameOf(TaskProject project) => project.IsInbox ? T("Eingang", "Inbox") : project.Name;

    public static TaskProject New() => new() { Color = "#808080" };

    public static Task<TaskProject> SaveAsync(TaskProject project, TaskProject? original, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var name = project.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Gib dem Projekt einen Namen.", "Give the project a name."), nameof(TaskProject.Name));
        }

        if (name.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(TaskProject.Name));
        }

        if (!project.IsInbox && (name.Equals("Eingang", StringComparison.CurrentCultureIgnoreCase) || name.Equals("Inbox", StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessException(T("„Eingang“ heißt schon der Eingang der Liste.", "“Inbox” is already the name of the list’s inbox."), nameof(TaskProject.Name));
        }

        if (All().Any(other => other.Id != project.Id && !other.IsInbox && other.TeamId == project.TeamId && other.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Ein Projekt „{0}“ gibt es schon.", "A project “{0}” already exists.", name), nameof(TaskProject.Name));
        }

        if (!Palette.IsColor(project.Color))
        {
            throw new BusinessException(T("Wähle eine Farbe.", "Choose a color."), nameof(TaskProject.Color));
        }

        if (project.IsInbox && project.IsArchived)
        {
            throw new BusinessException(T("Den Eingang kann man nicht archivieren.", "The inbox cannot be archived."), nameof(TaskProject.IsArchived));
        }

        var saved = project with
        {
            Id = project.Id.Length > 0 ? project.Id : Guid.NewGuid().ToString("D"),
            Name = name,
            SortOrder = original is null ? All().Select(other => other.SortOrder + 1).DefaultIfEmpty(0).Max() : project.SortOrder,
        };
        return TaskService.ChangeAsync(session, () => session.Source.SaveAsync(session.Index, saved, original, original is null ? "Angelegt" : "Gespeichert", cancellationToken), cancellationToken);
    }

    /// <summary>The view of a project (list, board, calendar), chosen at the top of its page: the project's, so every device shows it. In a MatDo list it is
    /// the one field that a member who may not manage a team project may change too.</summary>
    public static Task<TaskProject> SetViewAsync(TaskProject project, string view, CancellationToken cancellationToken = default)
    {
        if (!ProjectViews.IsKnown(view))
        {
            throw new BusinessException(T("Diese Ansicht gibt es nicht.", "This view does not exist."), nameof(TaskProject.View));
        }

        var session = LibraryService.RequireSession();
        var fresh = Find(project.Id) ?? project;
        if (fresh.View == view)
        {
            return Task.FromResult(fresh);
        }

        return TaskService.ChangeAsync(session, () => session.Source.SaveAsync(session.Index, fresh with { View = view }, fresh, "Ansicht", cancellationToken), cancellationToken);
    }

    /// <summary>Puts a project with its tasks into the trash; the inbox stays.</summary>
    public static Task DeleteAsync(TaskProject project, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureDeleteAllowed();
        var session = LibraryService.RequireSession();
        if (project.IsInbox)
        {
            throw new BusinessException(T("Den Eingang kann man nicht löschen.", "The inbox cannot be deleted."));
        }

        return TaskService.ChangeAsync(session, async () =>
        {
            await session.Source.DeleteAsync(session.Index, project, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public static Task<TaskProject> AddSectionAsync(TaskProject project, string name, CancellationToken cancellationToken = default)
    {
        var fresh = Find(project.Id) ?? project;
        var trimmed = CheckSectionName(fresh, name, null);
        var section = new ProjectSection { Id = Guid.NewGuid().ToString("D"), Name = trimmed, SortOrder = fresh.Sections.Select(other => other.SortOrder + 1).DefaultIfEmpty(0).Max() };
        return SaveAsync(fresh with { Sections = [.. fresh.Sections, section] }, fresh, cancellationToken);
    }

    public static Task<TaskProject> RenameSectionAsync(TaskProject project, string sectionId, string name, CancellationToken cancellationToken = default)
    {
        var fresh = Find(project.Id) ?? project;
        var trimmed = CheckSectionName(fresh, name, sectionId);
        return SaveAsync(fresh with { Sections = [.. fresh.Sections.Select(section => section.Id == sectionId ? section with { Name = trimmed } : section)] }, fresh, cancellationToken);
    }

    /// <summary>Removes a section; its tasks stay in the project without a section.</summary>
    public static async Task<TaskProject> DeleteSectionAsync(TaskProject project, string sectionId, CancellationToken cancellationToken = default)
    {
        var fresh = Find(project.Id) ?? project;
        var saved = await SaveAsync(fresh with { Sections = [.. fresh.Sections.Where(section => section.Id != sectionId)] }, fresh, cancellationToken);
        if (!LibraryService.IsServer)
        {
            foreach (var task in TaskService.All().Where(task => task.SectionId == sectionId).ToList())
            {
                await TaskService.SaveAsync(task with { SectionId = null }, task, cancellationToken);
            }
        }

        return saved;
    }

    /// <summary>Moves a section one place up (-1) or down (+1).</summary>
    public static Task<TaskProject> MoveSectionAsync(TaskProject project, string sectionId, int step, CancellationToken cancellationToken = default)
    {
        var fresh = Find(project.Id) ?? project;
        var sections = fresh.Sections.OrderBy(section => section.SortOrder).ToList();
        var index = sections.FindIndex(section => section.Id == sectionId);
        var target = index + step;
        if (index < 0 || target < 0 || target >= sections.Count)
        {
            return Task.FromResult(fresh);
        }

        (sections[index], sections[target]) = (sections[target], sections[index]);
        return SaveAsync(fresh with { Sections = [.. sections.Select((section, position) => section with { SortOrder = position })] }, fresh, cancellationToken);
    }

    private static string CheckSectionName(TaskProject project, string name, string? sectionId)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            throw new BusinessException(T("Gib dem Abschnitt einen Namen.", "Give the section a name."), "Section");
        }

        if (trimmed.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), "Section");
        }

        if (project.Sections.Any(section => section.Id != sectionId && section.Name.Equals(trimmed, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Einen Abschnitt „{0}“ gibt es schon.", "A section “{0}” already exists.", trimmed), "Section");
        }

        return trimmed;
    }
}

/// <summary>The labels of the open list.</summary>
public static class LabelService
{
    public const int MaxNameLength = 60;

    public static IReadOnlyList<TaskLabel> All() => LibraryService.Session?.Index.All<TaskLabel>() ?? [];

    public static TaskLabel? Find(string? id) => id is null ? null : LibraryService.Session?.Index.Find<TaskLabel>(id);

    public static TaskLabel? FindByName(string name) => All().FirstOrDefault(label => label.Name.Equals(name.Trim().TrimStart('@'), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Favourites first, then in their order and by name.</summary>
    public static IReadOnlyList<TaskLabel> List()
        => [.. All().OrderByDescending(label => label.IsFavorite).ThenBy(label => label.SortOrder).ThenBy(label => label.Name, StringComparer.CurrentCultureIgnoreCase)];

    public static TaskLabel New() => new() { Color = "#808080" };

    public static Task<TaskLabel> SaveAsync(TaskLabel label, TaskLabel? original, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var name = label.Name.Trim().TrimStart('@');
        if (name.Length == 0)
        {
            throw new BusinessException(T("Gib dem Label einen Namen.", "Give the label a name."), nameof(TaskLabel.Name));
        }

        if (name.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(TaskLabel.Name));
        }

        if (All().Any(other => other.Id != label.Id && other.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Ein Label „{0}“ gibt es schon.", "A label “{0}” already exists.", name), nameof(TaskLabel.Name));
        }

        if (!Palette.IsColor(label.Color))
        {
            throw new BusinessException(T("Wähle eine Farbe.", "Choose a color."), nameof(TaskLabel.Color));
        }

        var saved = label with
        {
            Id = label.Id.Length > 0 ? label.Id : Guid.NewGuid().ToString("D"),
            Name = name,
            SortOrder = original is null ? All().Select(other => other.SortOrder + 1).DefaultIfEmpty(0).Max() : label.SortOrder,
        };
        return TaskService.ChangeAsync(session, () => session.Source.SaveAsync(session.Index, saved, original, original is null ? "Angelegt" : "Gespeichert", cancellationToken), cancellationToken);
    }

    /// <summary>Deletes a label; the tasks lose it (MatDo does that itself).</summary>
    public static async Task DeleteAsync(TaskLabel label, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureDeleteAllowed();
        var session = LibraryService.RequireSession();
        if (!session.Source.IsServer)
        {
            foreach (var task in TaskService.All().Where(task => task.Labels.Contains(label.Id)).ToList())
            {
                await TaskService.SaveAsync(task with { Labels = [.. task.Labels.Where(id => id != label.Id)] }, task, cancellationToken);
            }
        }

        await TaskService.ChangeAsync(session, async () =>
        {
            await session.Source.DeleteAsync(session.Index, label, cancellationToken);
            return true;
        }, cancellationToken);
    }
}

/// <summary>The keywords of the quick add of the open list (<c>Einstellungen.json</c>; a MatDo list: MatDo's, read only).</summary>
public static class KeywordService
{
    public static ListSettings Get() => LibraryService.Session?.Index.Settings ?? ListSettings.Default;

    /// <summary>Saves the words per kind (a line of words separated by commas per kind).</summary>
    public static Task<ListSettings> SaveAsync(IReadOnlyDictionary<KeywordKind, string> words, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        if (session.Source.IsServer)
        {
            throw new BusinessException(T("Die Schlüsselwörter einer MatDo-Liste stellst du in MatDo ein (Einstellungen › Schlüsselwörter).", "You set the keywords of a MatDo list in MatDo (Settings › Keywords)."));
        }

        var keywords = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var all = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var (kind, text) in words)
        {
            var list = text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var word in list)
            {
                if (word.Length > 40 || word.Any(char.IsWhiteSpace))
                {
                    throw new BusinessException(F("„{0}“: ein Schlüsselwort ist ein Wort (höchstens 40 Zeichen).", "“{0}”: a keyword is one word (at most 40 characters).", word), kind.ToString());
                }

                if (!all.Add(word))
                {
                    throw new BusinessException(F("„{0}“ steht schon bei einer anderen Art.", "“{0}” is already used for another kind.", word), kind.ToString());
                }
            }

            keywords[ListSettings.KeyOf(kind)] = list;
        }

        var settings = Get() with { Keywords = keywords };
        return TaskService.ChangeAsync(session, () => session.Source.SaveSettingsAsync(session.Index, settings, cancellationToken), cancellationToken);
    }
}
