# The MatDo format

One JSON shape of every record serves all four kinds of lists: the files of a folder list, the items of a ThixCloud list and the bodies of MatDo's
app API ([MATDO-API.md](MATDO-API.md)). UTF-8, camelCase, dates `yyyy-MM-dd`, times `HH:mm`, moments ISO 8601 with offset
(`2026-12-09T14:32:00+01:00`), enums as their names. **Unknown properties are kept** when a client writes a record it read (a newer client's fields
survive an older one). Dates of tasks are "floating" (the person's day, no zone), like MatDo.

## Records

Every record has `id` (string), `revision` (a number raised by every save; in a MatDo list the server's), `updatedAt`, `updatedBy` (the device or
person that wrote it last).

### Project

```json
{
  "id": "4f1c…", "revision": 3, "updatedAt": "…", "updatedBy": "ANNA-PC",
  "name": "Haus und Garten", "color": "#4073ff", "parentId": null,
  "isInbox": false, "isFavorite": true, "isArchived": false, "sortOrder": 2,
  "sections": [ { "id": "9a…", "name": "Planung", "sortOrder": 0 } ],
  "view": "board",
  "teamId": null, "teamName": null
}
```

Exactly one project of a list has `isInbox`. In folder and ThixCloud lists its id is always **`inbox`** (stored name "Eingang"; the apps show it in
their language): two devices that start a new list at the same moment write the same record, so the cloud never holds two inboxes. A list that
has another project with `isInbox` (written by hand or by an older client) keeps `inbox` and moves that project's tasks into it. In a MatDo list the
inbox is MatDo's (its number, named in the person's language). `teamId`/`teamName` come only from MatDo (read only).
`color` is one of MatDo's palette (`ProjectService.Colors`).
`view` is how the project is shown: `list` (the default; a record without it is a list), `board` (Kanban: a column per section plus "Ohne
Abschnitt") or `calendar` (the tasks by their due date). It belongs to the **project**, not to a device – as in Todoist: a project switched to Kanban on
the iPhone opens as Kanban on the desktop and in MatDo's browser, for every member of a team. A client keeps a view it does not know as it came and
shows the list for it. Whether the calendar shows a month or a week is a choice of each device (not in the record).

### Label

```json
{ "id": "…", "revision": 1, "updatedAt": "…", "updatedBy": "…", "name": "wichtig", "color": "#808080", "isFavorite": false, "sortOrder": 0 }
```

### Task

```json
{
  "id": "7c0a…", "revision": 5, "updatedAt": "…", "updatedBy": "ANNA-PC", "createdAt": "…",
  "projectId": "4f1c…", "sectionId": null, "parentId": null,
  "content": "Angebot schreiben", "description": null,
  "priority": 1,
  "dueDate": "2026-12-11", "dueTime": "09:30",
  "recurrence": null, "recurrenceText": null,
  "deadlineDate": null,
  "labels": ["…label id…"],
  "isCompleted": false, "completedAt": null,
  "sortOrder": 4,
  "assigneeId": null, "assigneeName": null, "rotation": [],
  "source": "App",
  "comments": [ { "id": "…", "author": "Anna", "text": "…", "createdAt": "…", "authorId": "12" } ],
  "completions": [ { "id": "…", "at": "…", "by": "Anna", "dueDate": "2026-12-04", "nextDue": "2026-12-11" } ]
}
```

- `priority` 1 (highest) … 4 (none), as MatDo.
- `recurrence` is MatDo's rule (`d:1`, `wd`, `w:1:1,4`, `m:1:L`, `y:1`, options `;c` from the check-off, `;u=2027-06-30` end – grammar in MatDo's
  `Services/Recurrence.cs`), `recurrenceText` the words it was read from or MatDo's name of it.
- Checking off: a task without `recurrence` gets `isCompleted: true` and `completedAt`; a repeating task stays open and moves `dueDate` (and
  `deadlineDate` by the same number of days) to `Recurrence.NextDue`, opens its sub-tasks again, and past the end date it is completed. Every
  check-off adds a `completions` entry (newest first, at most 100 kept). Reopen takes back the newest one.
- Checking off, deleting and moving a task take its sub-tasks along (any depth).
- `source`: `App`, `Webhook`, `Offline`, `Mobile`.
- `assigneeId`/`assigneeName` and `rotation` only in team projects of MatDo: `rotation` lists the user ids of team members in order – a repeating task hands over to the next of them at each check-off (MatDo's "Putzplan"; `[]` = none). A comment's `authorId` is the MatDo user who wrote it (only one's own can be deleted); folder and cloud lists leave both out.

### Settings

`{ "id": "settings", "keywords": { "project": ["Projekt"], "label": ["Label"], "priority": ["Priorität"], "section": ["Abschnitt"],
"deadline": ["Frist"], "description": ["Beschreibung"] } }` – the words of MatDo's keywords (`KeywordKind`). A MatDo list reads them from the server.

## Folder lists

```
Projekte/Eingang.json                              a project with its sections (the file name is its name, made safe)
Projekte/Haus und Garten.json
Aufgaben/Haus und Garten/Rasen mähen.json          an open task, in the folder of its project
Aufgaben/Haus und Garten/Rasen mähen 7c0a1b.json   a second open task of the same name: the start of its id
Erledigt/2026/2026-12-09 Rasen mähen.json          a completed task (moved here at the check-off; reopened: back)
Labels/wichtig.json                                a label
Einstellungen.json                                 the settings (keywords)
.thixdo/library.json                               the list: id, name, created, formatVersion 1
.thixdo/journal/<device>.jsonl                     what each computer did (own file per computer, one line per change)
.thixdo/trash/<yyyy-MM-dd HHmmss>/…                what was deleted, in its old place
```

Names are made safe for every file system (no `/ \ : * ? " < > |`, no dot or space at the end, at most 90 characters). **The identity of a record is
the `id` inside the file, never its name or folder**: a renamed task, a task moved to another project, a project renamed (its task folder moves
with it) – all move their files. A sub-task lies beside its parent (its `parentId` says where it belongs). A task whose project is not in the list lies in `Aufgaben/Ohne Projekt/`; a project folder of `Aufgaben/` without tasks is removed. There is no database in the list; each
computer keeps an index as a cache, made again from the files at any time.

A save writes the file atomically, then appends a journal line of THIS device:
`{"t":"…","c":"Saved|Moved|Deleted|Completed|Reopened","p":"<path>","f":"<from path>","i":"<id>","s":"<summary>","d":"ANNA-PC"}`.
The other computers read only whole new lines and look at those files again – that is how a check-off on one computer shows on the others within
seconds. The journals are also the history of a record. When the file has another `revision` than the one the save started from, the save merges per
field (CONCEPT.md › Conflicts) and writes the merged record with the next revision.

## ThixCloud

App id **`do`** of MatCloud. The account has **one** ThixCloud list. What it is depends on the MatCloud (MatDesign `docs/PRODUCT-MODULES.md` sections 4
and 5); a client finds out with `GET <cloud>/api/v1/do/me`:

- **A MatCloud with MatDo's module** (`me` answers 200): the ThixCloud list **is a MatDo list** on that MatCloud – MatDo's app API at
  `<cloud>/api/v1/do` with the device token of the cloud connection ([MATDO-API.md › On a MatCloud](MATDO-API.md#on-a-matcloud-the-thixcloud-list)).
  The records are those of a MatDo list (MatDo's ids as strings, MatDo's inbox, the keywords from `me`, teams, assignees, the Putzplan); nothing of the
  list travels in the general sync any more.
- **An older MatCloud** (`me` answers 404): the list is mirrored record by record through the general sync, as below. The clients keep this path
  until their MatCloud has the module (they are released before the servers switch).

The general sync of app `do` (contract 1.26.0):

| Collection | Key | Data |
|---|---|---|
| `libraries` | list id | the other lists of the person (folder, NAS, MatDo) – name, kind, path or server – **never a password or token**, so another computer can offer them. Always through the general sync, also on a MatCloud with MatDo's module (there it is the only collection) |
| `projects` | project id | the project JSON (above) – only on an older MatCloud |
| `labels` | label id | the label JSON – only on an older MatCloud |
| `tasks` | task id | the task JSON – only on an older MatCloud |
| `settings` | `settings` | the settings JSON – only on an older MatCloud |

The ThixCloud list itself never travels in `libraries`. `UpdatedAt` of the item = `updatedAt` of the record; a delete is the tombstone of the item
(MatCloud keeps it). The cloud's rule is last writer wins per item; a push that lost gets the item that won (`Current`) – the client merges per field
against its base and pushes the merged record again. On an older MatCloud the desktop keeps the cloud list as a **local folder in the format above**
and mirrors it record by record (state in `mirror.json` beside its index, never in the list): a folder without `.thixdo/library.json` sends nothing
(above all no deletions). iOS keeps the items in its own store. A MatCloud with MatDo's module refuses pushes into `projects`, `labels`, `tasks` and
`settings` (403, „Bitte die App aktualisieren“).

### The move into MatDo (once per device)

When a MatCloud takes MatDo's module, it moves each account's items of `projects`, `labels`, `tasks` and `settings` into MatDo at the account's first
request to `/api/v1/do` and keeps their old keys for 90 days (`GET legacy-ids`). The desktop asks `me` at the first round of the cloud sync after the
start and then every 15 minutes while it answers 404 (at once when a push of a record is refused with 403). On 200 it moves its copy once:

1. The cloud list is closed while it moves. What this computer changed, made or deleted in the folder and had not pushed (compared with the bases in
   `mirror.json`) is replayed through MatDo's API after `me` and `legacy-ids`: the old keys (project, section, label, task; `inbox` = MatDo's inbox)
   become MatDo's ids; a change is a `PATCH` with only the changed fields (a check-off, a reopen, a comment and a section with their own calls); a task
   made here and never pushed is a `POST tasks` with a `clientId` derived from the list and its old id (a retry gives the same task); a project or
   label made here is taken over when MatDo has one of that name, else made; a deletion is a `DELETE`. The steps done are kept in `move.json` beside
   the index, so an interrupted move goes on where it stopped without doing anything twice. Changed keywords are not replayed (MatDo's keywords count
   from now on); a record MatDo refuses is logged.
2. The list keeps its id, its name and its place in the menu and becomes a MatDo list on the MatCloud (on this computer: `Library.ServerUrl` = the
   MatCloud, no folder). Everything else comes from MatDo's change feed (full at the first open). `matcloud.json` beside the index notes when, where and
   what was replayed or refused.
3. The old folder is renamed to `<name> (Sicherung <yyyy-MM-dd>)` beside it (where the system refuses the rename it stays where it is) and is never
   read or written again: a readable backup – also of a record MatDo refused and of the keywords. The person may delete it.

Signing in at another MatCloud or with another account makes the list a mirrored one again in a new folder (that MatCloud is asked next).

## Versions

`.thixdo/library.json` has `formatVersion` (1); a MatDo that finds a higher one opens the list read only. A cloud item or API record with a
`formatVersion` above the client's is shown but not written.
