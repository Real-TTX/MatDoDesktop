# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatDo is

The **task app** of the Thix family for **Windows, macOS and Linux** (desktop app with a window and a tray / menu bar icon) – the desktop sister of MatDo
(`../MatDo`, the self-hosted Todoist-like server): the quick add in one line, Eingang, Heute, Demnächst, projects with sections and sub-tasks, labels,
filter, Erledigt, repeating tasks, reminders. A **list** (in code: `Library`) is a folder of human-readable JSON files – every record a file named
after what it is – with `.thixdo/` (manifest, journals per device, trash): [docs/FORMAT.md](docs/FORMAT.md). **No database in the list**; each
computer keeps an index (`index.json`) as a cache. A list lives in a **folder** here, on an **SMB share** (several computers at once), in the
**MatCloud** (the account's one cloud list: on a MatCloud with MatDo's module a MatDo list there – `<cloud>/api/v1/do`; on an older MatCloud a
local folder in the format mirrored record by record) or on a **MatDo** server (its app API
`/api/apps/v1`: [docs/MATDO-API.md](docs/MATDO-API.md), MatDo `docs/APP-API.md`). The concept: [docs/CONCEPT.md](docs/CONCEPT.md).
**MatCloud** (sibling repository `../MatCloud`, app id `do`, contract 1.26.0). UI in **German and English** (MatDesign docs/LANGUAGES.md, MatDo is its pilot): the system decides, the setting Sprache/Language (Allgemein) overrides it at the next start; code, comments and identifiers English.
The sign-in at MatCloud starts with `https://matcloud.info` (`CloudSyncService.DefaultServerUrl`) while no cloud was used yet; the address used before stays, also after signing out.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign), SQLite (Microsoft.Data.Sqlite, only the
list of lists). Scaffolded from **MatBill** (itself from MatPhoto): setup, updates, autostart, tray, single instance, self test, snapshots, CI are
the same; the app follows MatDesign's rules DESK, TRAY, SETUP. Accent **#D03D33** (MatDo's red); the mark is MatDo's checklist (`branding/`).

## Build / run / test

- `dotnet build MatDo.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere `net10.0`
  (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test MatDo.slnx`:
  - `tests/MatDo.Tests` (no UI): the format (`FormatTests`: paths and safe names, unknown
    fields kept, check-off rules incl. repeating tasks / end date / sub-tasks / deadline shift / 100 completions, merge per field), folder lists
    (`DayTimelineTests`: the length, a task planned at a time, a repeating one only once, a free team task taken; `ProjectViewTests`: the field view, the board's moves with sub-tasks and order, the calendar and a task moved onto a day; `LibraryTests`: readable files, moves with name/project/completion, sub-tasks along, trash, two computers (a change shows on the other; different
    fields of one task both kept, also right after the other one renamed it), the quick add with keywords and page defaults, views, projects/sections/labels, a second inbox adopted, read only
    for a higher formatVersion (list and record), files written by hand, the index as cache, the sample list), MatDo against `FakeMatDo`
    (`MatDoTests`: sign-in in the browser, feed full/incremental/deleted/full again, members of a team project, PATCH with only the changed fields,
    server check-offs, server quick add and parse marks, offline queue with clientId and temp ids, 401 signs the list out), MatCloud against
    `FakeCloud` (`CloudSyncTests`: list definitions without secrets, the cloud list mirrored both ways, tombstones, a lost push merged per field and
    pushed again, no sends from a folder without `.thixdo/library.json`, ids from the cloud never paths; an old state of this computer never goes over a
    newer one: offline, signed out and in again, without a base, a deletion against a change, a save right after the file moved, a file in use, a folder emptied,
    away or an older copy of itself, a MatCloud whose data was deleted or that got an older backup back – `FakeCloud.ChangeElsewhere`, `DeleteElsewhere`, `DeleteData`, `Backup`/`Restore`), attachments of folder lists (`AttachmentTests`: the files of `Anhänge/<id>/` with journal lines, a taken name numbered, the limits, open/save/remove into the trash, deleting a task takes them along, another computer sees them, the MatCloud list takes none; `MatDoAttachmentTests` against `FakeMatDo`: up, cached download, only one's own removed, nothing queued offline, an older MatDo takes none), the MatCloud list on a MatCloud with MatDo's
    module (`CloudMatDoTests`: `FakeCloud.MatDo` = a `FakeMatDo` behind `/api/v1/do` with the protocol header and the import; 404 keeps the mirror and is
    asked only now and then, 200 switches – unsent changes replayed with the ids of `legacy-ids` (PATCH with only the changed fields, check-off, DELETE,
    POST with clientId, new label and section), the backup folder, nothing twice, a move broken off goes on without duplicates, a refused push asks at
    once, `libraries` still through the general sync, 401 signs the cloud out, an app switched off changes nothing), setup/autostart/updates (`PlatformTests`).
    No internet, no accounts.
  - `tests/MatDo.UiTests`: the UI rendered headless (`WindowTests`: first start, a project as board and calendar (keys, drags, the quick add of a day), Heute as the timeline (drags, the lower edge, keys, free time), a task in the hand (the card in the overlay, Esc, onto a column, a section, a day, a project and Heute of the menu), the quick add with marks and page defaults, a task edited, commented
    and checked off, sub-tasks fold, reorder, projects and labels made in their forms, filter and Erledigt, the quick add window, reminders, a
    read-only list, every page light/dark, About, no colour of its own; every test ends with no exception a handler threw on the dispatcher),
    `AttachmentTests` (the tab Anhänge: chosen, dropped through the headless window, pasted, a program refused, opened, saved, removed after the question, the history names the files; a file another computer added shows),
    `TitleBarTests`, `LibrarySignInTests` (the MatDo form signs in in the browser against `FakeMatDo` – linked from MatDo.Tests –, „In MatDo
    öffnen“, a signed-out MatDo list says so).
  Tests never touch real data, the Keychain, the registry or LaunchAgents (`TestData`). `SampleLibrary` (Core) makes the list "Privat" through the
  services and the quick add: tests, self test and snapshots use it.
- **Snapshots:** `dotnet run --project src/MatDo -- --snapshot docs/images [--language en]` draws every window headless (light, dark) from the sample list with the
  pinned clock 09.12.2026 08:15, version 1.0.0, computer ANNA-PC. A new page: add it to `Snapshot.cs` (`ThemedPictures`).
- `MatDo.exe --self-test <report>` checks the published (trimmed) program (JSON, SQLite, the sample list, the parser, MatDo's JSON, token store,
  shortcuts, every window); CI runs it after every Windows publish.
- **The MatCloud contract** (`src/MatDo.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again with
  `node ../MatCloud/tools/contract-copy.js src/MatDo.Core`. Collections: `libraries`, `projects`, `labels`, `tasks`, `settings`.
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")` / `F("{0} Aufgaben", "{0} tasks", n)` in `src/MatDo` (global static using of `MatDesktop.MatLanguage`), the same in `src/MatDo.Core` (`CoreLanguage`, reads the UI culture), `{mat:T Speichern, Save}` in AXAML. `App.ApplyLanguage` (in `App.Initialize`, from `AppSettings.Language`) sets the cultures of the process and `Languages.Current` of the domain; `Program.Main` starts with `MatRestart.WaitForPrevious`. Data stays German: folder and file names of a list, the stored name of the inbox (`ProjectService.NameOf` shows it), journal summaries (`TaskService.SummaryText` shows the known ones in English). Never change the German text of a pair without the tests (they read German: `GermanTexts` pins the culture in both test projects); `LanguageTests` opens every page in English and fails for a German word. Snapshots: `--language en` draws them in English (German without it); the self test runs in German.
- **MatDesktop** (`src/MatDo/MatDesktop/`, 0.6.8) is a COPY from MatDesign: never edit it here (the sidebar is our own `Controls/TaskSidebar`).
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
- **Linux** (x86-64): `scripts/package-linux.sh` builds `MatDo-linux-x64.tar.gz` with its `install.sh` (no root,
  `~/.local/opt/MatDo`; the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on an
  empty desktop in the CI job `linux`. A share of the network is one the file manager has mounted (`LinuxShares`). The three
  scripts and `LinuxApp.cs`, `LinuxShares.cs`, `LinuxFiles.cs` (temporary files belong to one user; files and mails handed to other programs: one from the Snap Store sees neither /tmp nor a hidden folder) are COPIES from MatLauncher (`tools/linux`; package, places and limits: its
  docs/LINUX.md): never edit them here, change them there and run `node tools/linux/copy.mjs ../MatDoDesktop`.

## Map

```
src/MatDo.Core       (no UI) models, business layer (static classes), list files, sources, infrastructure, native code (the domain: MatDo.Domain)
  MatCloud/           COPY of MatCloud's contract (CloudApps.Do, general sync, sign-in, CloudHandoff)
  Models/             Library
                      (LibraryKind Folder/NetworkShare/MatDo/Cloud), AppSettings (NotifyReminders, QuickAddHotkey), Hotkey, SyncState, BusinessException
  Files/              the format: LibraryLayout (PathOf a record with its project's name, SafeName, ShortId, folders), LibraryFiles (JSON options,
                      atomic writes, manifest), LibraryJournal (own file per device, whole lines, HistoryOf by id)
  Sources/            ITaskSource (Open/Scan/Poll, SaveAsync with the original = the base of a merge, Delete with sub-tasks, Complete/Reopen, Reorder,
                      comments, settings, server quick add/parse, members, events RemoteChanged/SignedOut) + attachments (AttachmentsUnavailableReason, list/add/remove/LocalFileOf), FolderSource (folder, share, cloud folder;
                      files move with name/project/completion, a project's task folder follows its name, per-field merge when the file has another
                      revision, inbox id `inbox`, a second inbox adopted, attachments in `Anhänge/<task id>/`), MatDoClient + MatDoSource (the app API, cursor feed, SSE events, PATCH with
                      only the changed fields, offline queue `queue.json` with clientId and `local-…` temp ids, 401 = signed out; `MatDoEndpoint`: a
                      MatDo server `/api/apps/v1` or a MatCloud with MatDo's module `/api/v1/do` + cloud token + `X-MatCloud-Protocol`, `legacy-ids`)
  Infrastructure/     LibraryIndex (records with path and stamp, settings, state; index.json per list on this computer), AppStore (matdo.db: the
                      lists with their protected secrets and sync state), AppPaths, AppInfo, AppClock, SettingsStore, TokenStore (DPAPI / Keychain),
                      CloudClient, Log, ProblemReports
  Platform/           NetworkShares, StorageException, FileSystemActions, Windows/ (shell link, keyboard hook), Mac/ (hot key, trash)
  Business/           TaskService (views Today/Upcoming/OfProject
                      (tree with sections)/OfLabel/Search/Completed, every change of a task), ProjectService (+ sections), LabelService, KeywordService,
                      QuickAddService (+ QuickAddDefaults, TaskFormat, ReminderService), LibraryService (CRUD of lists, open, scan, watch loop, MatDo
                      sign-in, EnsureCloudList, WebUrl/WebUrlOf), LibrarySession, CloudSyncService (the loop: read, send, long poll) + CloudSyncItems
                      (libraries) + CloudRecordMirror (the records of the mirrored cloud list; mirror.json with the base of each record and what waits; `Unsent`) + CloudListMove (asks `me`, moves the
                      cloud list into MatDo on the MatCloud once: replay with legacy ids, `move.json`, backup folder, `matcloud.json`), HotkeyService, SampleLibrary, AccessPolicy, SettingsService,
                      UpdateService, AutostartService, InstallService, InstallerOptions, MacAppBundle, Database, Format,
                      AttachmentService + AttachmentText (the limits: MatDo.Domain's AttachmentRules)
src/MatDo            the app (Avalonia): App (start, single instance, setup, tray, reminders every 20 s, the global shortcut), MainWindow (title bar
                      with the list chooser, TaskSidebar, page host with history; keys Ctrl+1..5, Q / Ctrl+N quick add, Ctrl+, F5 Esc), Pages/
                      (TaskViewPage = Eingang/Heute/Demnächst/Projekt/Label with quick add and sections; a project in its view – list, TaskBoard or TaskCalendar, TaskForm (Aufgabe, Unteraufgaben, Kommentare,
                      Anhänge (Controls/AttachmentPanel; files dropped on the page or pasted with Strg+V), Verlauf), FiltersPage + CompletedPage, ProjectsPage + ProjectForm, LabelsPage + LabelForm, LibrariesPage + LibraryForm (MatDo:
                      „Im Browser anmelden“, „In MatDo öffnen“), SettingsPage (Allgemein, Aufgaben (reminders, shortcut, keywords), MatCloud, Updates,
                      Erweitert), AboutPage), Controls/ (TaskSidebar, TaskList (rows, fold, drag, context menu), TaskBoard (Kanban: columns = sections, cards dragged or Alt+arrows), TaskDrag (a task in the hand: the card that follows the pointer, the line of its place, drops onto the menu – TaskDrops),
                      TaskDay (the timeline of Heute: what has no time at the left, the day at the right, drag or Alt+arrows, the lower edge = how long),
                      TaskCalendar (month/week, drag or Alt+arrows onto a day, the strip without a date), TaskMenu (+ QuickAddFlyouts: the quick add of
                      a column or a day), TaskCells (check circle, chips),
                      QuickAddBox (marks over the text, chips), DuePanel (date, time, repeat presets and own rule), ColorChoice, PageFrame, PageActions,
                      EntryList, DataTable, ListToolbar, ActionBar, FormFields, …), Dialogs/ (QuickAddWindow, ConfirmDialog, AskTextDialog, …), Tray/,
                      Setup/, SelfTest, Snapshot
tests/                MatDo.Tests (FakeCloud, FakeMatDo), MatDo.UiTests (the parser's own tests and fixtures are MatDo.Domain's, in MatDo)
docs/                 CONCEPT.md, FORMAT.md, ATTACHMENTS.md, MATDO-API.md, images/ (snapshots)
```

## Rules

- **The files are the truth.** The index is a cache per computer; never put a database on the share. Every write goes through `ITaskSource` (the file
  atomically, then a journal line of THIS device), then the index. A save carries the record it started from (`original`); when the file has another
  revision or time, the save **merges per field** (`TaskRules.Merge`: what this save changed wins, the rest from the newer version, comments and check-offs by
  id) – nothing is locked, nothing overwritten silently. When the file is not where the index says (renamed, checked off or deleted elsewhere a moment ago),
  the folder is read first (`FolderSource.EntryOf`). A MatDo list sends only the changed fields (PATCH) – the server keeps the rest.
- **Check-offs** only through `TaskService.CompleteAsync`/`ReopenAsync` → the source (`TaskRules.Complete`/`Reopen` in folder lists, the server in
  MatDo). Moving, completing and deleting take sub-tasks along (any depth).
- **The inbox** of a folder or cloud list has the id `inbox` (FORMAT.md); a second project with `isInbox` gives its tasks to it and goes into the trash.
- **Cloud list**: one per account, made when the computer connects (`LibraryService.EnsureCloudList`, folder `Dokumente/MatDo/MatCloud`); **the sync reads
  before it sends**, always (Decisions); a folder without `.thixdo/library.json` sends nothing (above all no deletions); two write into this folder, the sync
  and the open list: only under `CloudRecordMirror.Writing`; ids from the cloud are checked (`CloudRecordMirror.IsSafeId`); its definition
  never travels in `libraries`. Secrets (share passwords, MatDo tokens) stay on each computer (TokenStore), never in the cloud.
- **Cloud list on a MatCloud with MatDo's module** (MatDesign `docs/PRODUCT-MODULES.md` 4/5, FORMAT.md › MatCloud): `CloudListMove.CheckAsync` runs in every
  round of `CloudSyncService` (asks `GET /api/v1/do/me` at the first round, then every 15 min while 404 or 401 – a MatCloud before the module answers every unknown address with 401, so only the general sync says that the computer is signed out –, at once on a 403 of a record push). On 200 the
  list is moved ONCE: closed, `CloudRecordMirror.Unsent` replayed through MatDo's API (`me` first, then `legacy-ids`; steps in `move.json`, never twice; it comes after the pull, and what somebody changed in MatDo later than here stays: `Replay.IsNewerThere`),
  then `Library.ServerUrl` = the MatCloud and no folder (`Library.IsOnMatCloud`) – same id, name and place; the old folder becomes
  `<name> (Sicherung <date>)`. `LibraryService.CreateSource` opens it as `MatDoSource` with `MatDoEndpoint.MatCloud` and the cloud's device token
  (`CloudSyncService.Connection`); a 401 signs the CLOUD out (`CloudSyncService.DeviceRemoved`). The mirror is off for it (`CloudRecordMirror.CloudList`
  is null), `libraries` keep going through the general sync. A 404 or 401 (older MatCloud) changes nothing – both paths stay until every MatCloud has the module.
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
- **An old state of this computer never goes over newer changes in MatCloud** (23.12.2026; FORMAT.md › MatCloud, CONCEPT.md › Conflicts; the iPhone reads
  first, too). MatCloud compares only the time of whole records, so the client decides: `CloudSyncService.RoundAsync` pulls, then pushes, until nothing is left to
  send. `CloudRecordMirror` merges a record changed on both sides against its base, the version both had (`mirror.json`): per field, a field both changed is
  the later one's; without a base the later version as a whole, with the comments, check-offs and sections of both. The merge is stamped 2 ms after the
  later of the two, so it goes up, but never over what a third device changed after them.
  - The bases outlive signing out: only another account forgets them (`IsSameAccount`; the addresses of matcloud.info are one server).
  - `LastRevision` 0 = everything is read again: after a sign-in, when the cloud's highest revision is below the one read, when `mirror.json` is missing or
    of an older MatDo, and when the folder was made anew (`MirrorState.Folder` = `created` of its `library.json`: what is missing in it was not deleted).
    What the cloud does not know any more goes up again.
  - An older copy of the folder (a backup is back) does not have the mark of the last `Save` (`.thixdo/mirror/<device>.json` = `MirrorState.Mark`): everything
    is read again, too, the bases stay. A single older file (`IsOlder`: its time before the base's, its revision not above – a save raises the revision
    whatever the clock says) is never sent, the base takes its place (`PutBack`).
  - What cannot be taken over right now (a file in use, the drive away, a record this MatDo cannot read or merge) waits in `mirror.json`; that record is not
    sent before. One record never stops the others (`TakeOrWait`).
  - A deletion counts from its time in the journal; a file removed by hand deletes only what nobody changed since, and never the inbox.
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
  or week: `AppSettings.CalendarWeek` of this computer; the title of a task is cut at the edge of its day. A drag goes only to what is on the screen (no scrolling while dragging): the menu's „Kein
  Datum“ and Alt+arrows reach the rest.
- **Views of all tasks** (`FiltersPage`, 1.1.2027, as MatDo's "Filter & Suche"): the same switch (`Controls/ViewSwitch`, one for both pages), here this computer's choice
  (`AppSettings.AllTasksView`, also in `SettingsService.Remember`; a project keeps its own). Board: `TaskService.BoardOf(TaskFilter)` – a column per project with a
  task (the inbox always while nothing is filtered), a card into another column = `MoveToProjectAsync`, no order of its own. Calendar: `TaskService.CalendarOf(TaskFilter, …)`.
  With nothing filtered a sub-task is no card of its own, with a filter every task that matches is one.
- **How long a task takes and the timeline of Heute** (25.12.2026, MatDo.Domain 1.4): `TaskItem.DurationMinutes` (1–1440, also without a date) and `PlannedAt` (the
  time of just this occurrence of a repeating task, valid only on its date). **Read `task.Time`, never `DueTime`, for where a task stands now** (rows, order, calendar,
  reminders; `DueTime` is the task's own time: the form, later occurrences); `TaskService.Check` ends `PlannedAt` with every other date, time or rule.
  `TaskService.PlanAsync(task, day, time)` is every move in the timeline (`TaskRules.Plan`; a team task of a MatDo list that nobody has gets `ITaskSource.PersonId` as
  its assignee), `SetDurationAsync` the lower edge. `TaskDay` draws `DayPlan.Layout` (the domain's: hours with tasks higher than free ones, columns, free time) and
  drags with `TaskDrag`; the choice Liste | Zeitleiste is `AppSettings.TodayTimeline` of this computer (a new remembered field also goes into
  `SettingsService.Remember`). A MatDo server without the feature `duration` in `me` (`LibraryService.PlansDays` false) is offered neither length nor timeline, and
  the quick add leaves "30 Min." in the title.
- **Dragging** (11.12.2026): every drag goes through `TaskDrag` – a card of the task (straight, with a shadow of `Mat.Overlay`) follows the pointer in the
  window's overlay layer and names the target (→ Planung, → Morgen, → Arbeit), the source stays faded, a line shows the place where an order counts,
  Esc puts it back. Over the menu a task goes onto Eingang or a project (`MoveToProjectAsync`, sub-tasks along) or Heute (`ScheduleOnAsync`);
  its own project and a task already due today are no targets (`TaskDrops.Describe`). The list drags in every view that can be written: within
  its group = the order (projects, inbox), under another section's heading = that section (`MoveToSectionAsync`), under a day of Demnächst (or
  Heute) = that day; a group begins at the middle of its heading, so an empty day takes what lies under its heading.
- **Attachments** (15.12.2026, [docs/ATTACHMENTS.md](docs/ATTACHMENTS.md)): in a folder or NAS list the files of `Anhänge/<task id>/` (by id, decided 16.12.) are the attachments
  of the task (no field in the record, so nothing to merge; a file put there by hand counts); written under `.tmp-…` and renamed, a journal line
  `Anhang hinzugefügt` / `Anhang entfernt` with the file's path and the task's id (another computer's poll sees it and the open page refreshes); removed
  and deleted with the task into the trash of the list. Limits in `AttachmentRules`: 25 MB per file, 50 per task, no programs or scripts (a program
  put there by hand is listed, never opened); the limits are MatDo.Domain's `AttachmentRules` (1.3.0), the sentences `AttachmentText`. **MatDo lists**: the field
  `attachments` of a task (`AttachedFile` with `AddedBy`, `CanRemove` = one's own), upload `tasks/{id}/attachments?name=` and download `attachments/{id}` with
  a client of a 10-minute timeout, the download cached in the list's folder of this computer (`attachments/<id>/<name>`), never queued offline; a MatDo
  whose `me` lacks the feature takes none. The MatCloud list takes none yet (`ITaskSource.AttachmentsUnavailableReason`: MatCloud's Drive is not open to
  `do`). Pasting uses Avalonia's clipboard (files, or a bitmap saved as PNG).
