# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatDo is

The **task app** of the Thix family for **Windows and macOS** (desktop app with a window and a tray / menu bar icon) – the desktop sister of MatDo
(`../MatDo`, the self-hosted Todoist-like server): the quick add in one line, Eingang, Heute, Demnächst, projects with sections and sub-tasks, labels,
filter, Erledigt, repeating tasks, reminders. A **list** (in code: `Library`) is a folder of human-readable JSON files – every record a file named
after what it is – with `.thixdo/` (manifest, journals per device, trash): [docs/FORMAT.md](docs/FORMAT.md). **No database in the list**; each
computer keeps an index (`index.json`) as a cache. A list lives in a **folder** here, on an **SMB share** (several computers at once), in the
**ThixCloud** (the account's one cloud list: on a MatCloud with MatDo's module a MatDo list there – `<cloud>/api/v1/do`; on an older MatCloud a
local folder in the format mirrored record by record) or on a **MatDo** server (its app API
`/api/apps/v1`: [docs/MATDO-API.md](docs/MATDO-API.md), MatDo `docs/APP-API.md`). The concept: [docs/CONCEPT.md](docs/CONCEPT.md).
**ThixCloud** = MatCloud (sibling repository `../MatCloud`, app id `do`, contract 1.26.0). UI language German; code, comments and identifiers English.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign), SQLite (Microsoft.Data.Sqlite, only the
list of lists). Scaffolded from **MatBill** (itself from MatPhoto): setup, updates, autostart, tray, single instance, self test, snapshots, CI are
the same; the app follows MatDesign's rules DESK, TRAY, SETUP. Accent **#D03D33** (MatDo's red); the mark is MatDo's checklist (`branding/`).

## Build / run / test

- `dotnet build MatDo.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere `net10.0`
  (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test MatDo.slnx`:
  - `tests/MatDo.Tests` (no UI): the format (`FormatTests`: paths and safe names, unknown
    fields kept, check-off rules incl. repeating tasks / end date / sub-tasks / deadline shift / 100 completions, merge per field), folder lists
    (`ProjectViewTests`: the field view, the board's moves with sub-tasks and order, the calendar and a task moved onto a day; `LibraryTests`: readable files, moves with name/project/completion, sub-tasks along, trash, two computers (a change shows on the other; different
    fields of one task both kept), the quick add with keywords and page defaults, views, projects/sections/labels, a second inbox adopted, read only
    for a higher formatVersion (list and record), files written by hand, the index as cache, the sample list), MatDo against `FakeMatDo`
    (`MatDoTests`: sign-in in the browser, feed full/incremental/deleted/full again, members of a team project, PATCH with only the changed fields,
    server check-offs, server quick add and parse marks, offline queue with clientId and temp ids, 401 signs the list out), ThixCloud against
    `FakeCloud` (`CloudSyncTests`: list definitions without secrets, the cloud list mirrored both ways, tombstones, a lost push merged per field and
    pushed again, no sends from a folder without `.thixdo/library.json`, ids from the cloud never paths), the ThixCloud list on a MatCloud with MatDo's
    module (`CloudMatDoTests`: `FakeCloud.MatDo` = a `FakeMatDo` behind `/api/v1/do` with the protocol header and the import; 404 keeps the mirror and is
    asked only now and then, 200 switches – unsent changes replayed with the ids of `legacy-ids` (PATCH with only the changed fields, check-off, DELETE,
    POST with clientId, new label and section), the backup folder, nothing twice, a move broken off goes on without duplicates, a refused push asks at
    once, `libraries` still through the general sync, 401 signs the cloud out, an app switched off changes nothing), setup/autostart/updates (`PlatformTests`).
    No internet, no accounts.
  - `tests/MatDo.UiTests`: the UI rendered headless (`WindowTests`: first start, a project as board and calendar (keys, drags, the quick add of a day), a task in the hand (the card in the overlay, Esc, onto a column, a section, a day, a project and Heute of the menu), the quick add with marks and page defaults, a task edited, commented
    and checked off, sub-tasks fold, reorder, projects and labels made in their forms, filter and Erledigt, the quick add window, reminders, a
    read-only list, every page light/dark, About, no colour of its own; every test ends with no exception a handler threw on the dispatcher),
    `TitleBarTests`, `LibrarySignInTests` (the MatDo form signs in in the browser against `FakeMatDo` – linked from MatDo.Tests –, „In MatDo
    öffnen“, a signed-out MatDo list says so).
  Tests never touch real data, the Keychain, the registry or LaunchAgents (`TestData`). `SampleLibrary` (Core) makes the list "Privat" through the
  services and the quick add: tests, self test and snapshots use it.
- **Snapshots:** `dotnet run --project src/MatDo -- --snapshot docs/images` draws every window headless (light, dark) from the sample list with the
  pinned clock 09.12.2026 08:15, version 1.0.0, computer ANNA-PC. A new page: add it to `Snapshot.cs` (`ThemedPictures`).
- `MatDo.exe --self-test <report>` checks the published (trimmed) program (JSON, SQLite, the sample list, the parser, MatDo's JSON, token store,
  shortcuts, every window); CI runs it after every Windows publish.
- **The MatCloud contract** (`src/MatDo.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again with
  `node ../MatCloud/tools/contract-copy.js src/MatDo.Core`. Collections: `libraries`, `projects`, `labels`, `tasks`, `settings`.
- **MatDesktop** (`src/MatDo/MatDesktop/`, 0.5.1) is a COPY from MatDesign: never edit it here (the sidebar is our own `Controls/TaskSidebar`).
  The menu of the program on macOS (MatAppMenu: `DisableDefaultApplicationMenuItems = true` in the `MacOSPlatformOptions` of `Program.BuildAvaloniaApp` – not `UseMatAppMenu()`, which those options would undo – and `MatAppMenu.Install` in `App.Initialize`): „Über MatDo“ opens the About page, „Einstellungen …“ (⌘,) the settings page (both through `ShowMainWindow`, also when the window is hidden); „MatDo beenden“ (⌘Q) = `ExitApplication`, the tray's Beenden.
- **The domain is the package MatDo.Domain** (MatDo's repository, `src/MatDo.Domain`; MatDesign `docs/DOMAIN-PACKAGES.md`): the parser (`QuickAddParser`,
  `Recurrence`, `KeywordKind` – `MatDo.Domain.Parsing`), the dates and texts (`Dates`, `Text`, `Languages` – `MatDo.Domain.Texts`), the records of the format
  and the rules of tasks (`TaskItem`, `TaskProject`, `TaskLabel`, `ListSettings`, `Palette`, `RecordFormat`, `TaskRules` – `MatDo.Domain.Records`). Never copied
  here: its version is `MatDoDomainVersion` in `Directory.Build.props` (the three namespaces are global usings there), it comes from GitHub Packages
  (`nuget.config`; CI: `NUGET_AUTH_TOKEN` = the workflow's token; a computer: `NUGET_AUTH_TOKEN` = a token with read:packages, e.g. `gh auth token` after
  `gh auth refresh -s read:packages`). A change of the domain is made in MatDo (its tests and fixtures), published as a new version, then raised here.
  `LibraryFiles.Options` puts the records' source-generated contracts (`RecordJsonContext`) first: the trimmed program needs no reflection for them.
- The global shortcut (`HotkeyService`, `Platform/Windows/WindowsKeyboardHook`, `Platform/Mac/MacHotkey`) is a copy of ThixFred's.
- Icons: `cd tools && npm install && node logo.js && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/MatDo/Assets`.
  render-icons.js uses Playwright's headless shell, never Edge with a fresh profile.
- `MATDO_DATA_DIR=<folder>` runs an own instance with its own data (and its own device id: a second "computer").
- `scripts/package-macos.sh` builds `MatDo.app`, the update zip and the dmg.

## Map

```
src/MatDo.Core       (no UI) models, business layer (static classes), list files, sources, infrastructure, native code (the domain: MatDo.Domain)
  MatCloud/           COPY of MatCloud's contract (CloudApps.Do, general sync, sign-in, CloudHandoff)
  Models/             Library
                      (LibraryKind Folder/NetworkShare/MatDo/Cloud), AppSettings (NotifyReminders, QuickAddHotkey), Hotkey, SyncState, BusinessException
  Files/              the format: LibraryLayout (PathOf a record with its project's name, SafeName, ShortId, folders), LibraryFiles (JSON options,
                      atomic writes, manifest), LibraryJournal (own file per device, whole lines, HistoryOf by id)
  Sources/            ITaskSource (Open/Scan/Poll, SaveAsync with the original = the base of a merge, Delete with sub-tasks, Complete/Reopen, Reorder,
                      comments, settings, server quick add/parse, members, events RemoteChanged/SignedOut), FolderSource (folder, share, cloud folder;
                      files move with name/project/completion, a project's task folder follows its name, per-field merge when the file has another
                      revision, inbox id `inbox`, a second inbox adopted), MatDoClient + MatDoSource (the app API, cursor feed, SSE events, PATCH with
                      only the changed fields, offline queue `queue.json` with clientId and `local-…` temp ids, 401 = signed out; `MatDoEndpoint`: a
                      MatDo server `/api/apps/v1` or a MatCloud with MatDo's module `/api/v1/do` + cloud token + `X-MatCloud-Protocol`, `legacy-ids`)
  Infrastructure/     LibraryIndex (records with path and stamp, settings, state; index.json per list on this computer), AppStore (matdo.db: the
                      lists with their protected secrets and sync state), AppPaths, AppInfo, AppClock, SettingsStore, TokenStore (DPAPI / Keychain),
                      CloudClient, Log, ProblemReports
  Platform/           NetworkShares, StorageException, FileSystemActions, Windows/ (shell link, keyboard hook), Mac/ (hot key, trash)
  Business/           TaskService (views Today/Upcoming/OfProject
                      (tree with sections)/OfLabel/Search/Completed, every change of a task), ProjectService (+ sections), LabelService, KeywordService,
                      QuickAddService (+ QuickAddDefaults, TaskFormat, ReminderService), LibraryService (CRUD of lists, open, scan, watch loop, MatDo
                      sign-in, EnsureCloudList, WebUrl/WebUrlOf), LibrarySession, CloudSyncService + CloudSyncItems (libraries) + CloudRecordMirror (the
                      records of the mirrored cloud list, mirror.json with the base of each record, `Unsent`) + CloudListMove (asks `me`, moves the
                      cloud list into MatDo on the MatCloud once: replay with legacy ids, `move.json`, backup folder, `matcloud.json`), HotkeyService, SampleLibrary, AccessPolicy, SettingsService,
                      UpdateService, AutostartService, InstallService, InstallerOptions, MacAppBundle, Database, Format
src/MatDo            the app (Avalonia): App (start, single instance, setup, tray, reminders every 20 s, the global shortcut), MainWindow (title bar
                      with the list chooser, TaskSidebar, page host with history; keys Ctrl+1..5, Q / Ctrl+N quick add, Ctrl+, F5 Esc), Pages/
                      (TaskViewPage = Eingang/Heute/Demnächst/Projekt/Label with quick add and sections; a project in its view – list, TaskBoard or TaskCalendar, TaskForm (Aufgabe, Unteraufgaben, Kommentare,
                      Verlauf), FiltersPage + CompletedPage, ProjectsPage + ProjectForm, LabelsPage + LabelForm, LibrariesPage + LibraryForm (MatDo:
                      „Im Browser anmelden“, „In MatDo öffnen“), SettingsPage (Allgemein, Aufgaben (reminders, shortcut, keywords), ThixCloud, Updates,
                      Erweitert), AboutPage), Controls/ (TaskSidebar, TaskList (rows, fold, drag, context menu), TaskBoard (Kanban: columns = sections, cards dragged or Alt+arrows), TaskDrag (a task in the hand: the card that follows the pointer, the line of its place, drops onto the menu – TaskDrops),
                      TaskCalendar (month/week, drag or Alt+arrows onto a day, the strip without a date), TaskMenu (+ QuickAddFlyouts: the quick add of
                      a column or a day), TaskCells (check circle, chips),
                      QuickAddBox (marks over the text, chips), DuePanel (date, time, repeat presets and own rule), ColorChoice, PageFrame, PageActions,
                      EntryList, DataTable, ListToolbar, ActionBar, FormFields, …), Dialogs/ (QuickAddWindow, ConfirmDialog, AskTextDialog, …), Tray/,
                      Setup/, SelfTest, Snapshot
tests/                MatDo.Tests (FakeCloud, FakeMatDo), MatDo.UiTests (the parser's own tests and fixtures are MatDo.Domain's, in MatDo)
docs/                 CONCEPT.md, FORMAT.md, MATDO-API.md, images/ (snapshots)
```

## Rules

- **The files are the truth.** The index is a cache per computer; never put a database on the share. Every write goes through `ITaskSource` (the file
  atomically, then a journal line of THIS device), then the index. A save carries the record it started from (`original`); when the file has another
  revision, the save **merges per field** (`TaskRules.Merge`: what this save changed wins, the rest from the newer version, comments and check-offs by
  id) – nothing is locked, nothing overwritten silently. A MatDo list sends only the changed fields (PATCH) – the server keeps the rest.
- **Check-offs** only through `TaskService.CompleteAsync`/`ReopenAsync` → the source (`TaskRules.Complete`/`Reopen` in folder lists, the server in
  MatDo). Moving, completing and deleting take sub-tasks along (any depth).
- **The inbox** of a folder or cloud list has the id `inbox` (FORMAT.md); a second project with `isInbox` gives its tasks to it and goes into the trash.
- **Cloud list**: one per account, made when the computer connects (`LibraryService.EnsureCloudList`, folder `Dokumente/MatDo/ThixCloud`); a folder
  without `.thixdo/library.json` sends nothing (above all no deletions); ids from the cloud are checked (`CloudRecordMirror.IsSafeId`); its definition
  never travels in `libraries`. Secrets (share passwords, MatDo tokens) stay on each computer (TokenStore), never in the cloud.
- **Cloud list on a MatCloud with MatDo's module** (MatDesign `docs/PRODUCT-MODULES.md` 4/5, FORMAT.md › ThixCloud): `CloudListMove.CheckAsync` runs in every
  round of `CloudSyncService` (asks `GET /api/v1/do/me` at the first round, then every 15 min while 404, at once on a 403 of a record push). On 200 the
  list is moved ONCE: closed, `CloudRecordMirror.Unsent` replayed through MatDo's API (`me` first, then `legacy-ids`; steps in `move.json`, never twice),
  then `Library.ServerUrl` = the MatCloud and no folder (`Library.IsOnMatCloud`) – same id, name and place; the old folder becomes
  `<name> (Sicherung <date>)`. `LibraryService.CreateSource` opens it as `MatDoSource` with `MatDoEndpoint.MatCloud` and the cloud's device token
  (`CloudSyncService.Connection`); a 401 signs the CLOUD out (`CloudSyncService.DeviceRemoved`). The mirror is off for it (`CloudRecordMirror.CloudList`
  is null), `libraries` keep going through the general sync. A 404 (older MatCloud) changes nothing – both paths stay until every MatCloud has the module.
- Business layer: **static classes** only; no file I/O in models or UI; **every permission and policy check in the business layer** (`AccessPolicy`,
  `LibrarySession.EnsureWritable` = the source's `ReadOnlyReason`), the UI only disables what is not allowed.
- Names say what things are; Microsoft C# conventions; `BusinessException(message, field)` for errors a person can fix (shown at the field via
  `FormFields` / `PageActions.RunAsync`).
- UI: CRUD = list page (toolbar above, actions below left from positive to negative with delete separated, pagination below right) + form page
  (Speichern, Zurück, gap, Löschen); tabs for areas; icons from the MatDesktop sprite; **colours only from MatDesktop resources** (`Use(...)`, checked by
  a UI test) – the only data colours are those a person chose for a project or label from MatDo's palette (`TaskCells.DataBrush`). Priorities:
  p1 Mat.Danger, p2 Mat.Warning, p3 Mat.Info. A control that is added to a panel more than once must be built once. About opens from the version at the
  foot of the menu. No command palette.
- Versioning: release `<major>.<minor>.<build>-<date>` (main), nightly `nightly-<build>-<date>` (dev), local `local-<date>`.
- Git: branches `main` (release) and `dev` (nightly). Commits only under the owner's name – no co-author trailers, no assistant names in commits,
  PRs or branch names.

## Decisions (not in the docs before)

- Folder lists: a task whose project is missing lies in `Aufgaben/Ohne Projekt/`; an empty project folder of `Aufgaben/` is removed.
- The manifest has `created` (and `createdBy`); journal ids are strings (`"i": "7c0a…"`).
- The auto-made inbox of the **cloud** list is stamped `updatedAt` 1970-01-01, so the inbox of another device (with its sections) always wins over it.
- A cloud record that lost a push, or that came newer while this computer changed it, is merged against the version both had (`mirror.json` keeps it) and
  stamped later than both, so the merge goes up with the next round.
- MatDo lists: tasks (create, change, check off, reopen, delete, reorder, comments, quick add) are queued offline; **projects, labels and sections need the
  connection** (refused with a sentence offline). The keywords of a MatDo list are MatDo's (read only here). The quick add of a MatDo list made offline
  keeps the raw text and lets MatDo parse it when it is sent (`tasks/quick` with its clientId).
- The repeat panel offers MatDo's presets and an own rule; the recurrence text of a rule picked by hand is dropped (MatDo names it).
- Reminders fire at the task's time (no "minutes before" setting yet), at most five at once; Windows/macOS notifications through MatDesktop's
  `MatNotification` (the same as every Thix tray message).
- Default global shortcut of the quick add: Ctrl+Alt+A (empty = none).
- **Views of a project** (10.12.2026, CONCEPT.md): `TaskProject.View` (`list`/`board`/`calendar`, a newer client's kept, shown as the list) is the
  project's – `ProjectService.SetViewAsync` (in a MatDo list a `PATCH` with only `view`, allowed to every member). Board: `TaskService.BoardOf`
  (the top tasks of `OfProject`), `MoveToSectionAsync` (sub-tasks along, a sub-task becomes a task, then the column's order). Calendar:
  `ProjectCalendar` (MatDo.Domain 1.1, `MatDo.Domain.Calendar`; `CalendarDay`/`CalendarItem` are global aliases for this app's `TaskRow` in Directory.Build.props), `TaskService.CalendarOf`,
  `ScheduleOnAsync` (keeps time and rule = this date only; `SetDueAsync` of the menus still snaps a repeating task to its rule's next day). Month
  or week: `AppSettings.CalendarWeek` of this computer. A drag goes only to what is on the screen (no scrolling while dragging): the menu's „Kein
  Datum“ and Alt+arrows reach the rest.
- **Dragging** (11.12.2026): every drag goes through `TaskDrag` – a card of the task (straight, with a shadow of `Mat.Overlay`) follows the pointer in the
  window's overlay layer and names the target (→ Planung, → Morgen, → Arbeit), the source stays faded, a line shows the place where an order counts,
  Esc puts it back. Over the menu a task goes onto Eingang or a project (`MoveToProjectAsync`, sub-tasks along) or Heute (`ScheduleOnAsync`);
  its own project and a task already due today are no targets (`TaskDrops.Describe`). The list drags in every view that can be written: within
  its group = the order (projects, inbox), under another section's heading = that section (`MoveToSectionAsync`), under a day of Demnächst (or
  Heute) = that day; a group begins at the middle of its heading, so an empty day takes what lies under its heading.
