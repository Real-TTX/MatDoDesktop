# MatDo – the concept

MatDo is the **task app** of the Thix family for **Windows and macOS** (Avalonia + MatDesktop, window and tray / menu bar icon); its phone sister
is the iPhone and iPad app **MatDo** in the repository MatDoMobile (SwiftUI, `ios/`), which speaks the same format. Both belong to **MatDo** (`../MatDo`, the self-hosted task server with the
Todoist-like quick add, teams and webhook), built the way MatPhoto and MatBill are built: the app works on a **list** (a library of tasks),
and a list lives where the person wants it.

## Where a list lives

| Kind | What it is | Desktop | iOS |
|---|---|---|---|
| **Ordner** | a folder of readable JSON files on this computer ([FORMAT.md](FORMAT.md)) | yes | – |
| **NAS** (SMB) | the same folder on a share; several computers at once, no database on the share | yes | – |
| **MatCloud** | the account's one list in MatCloud, app id `do` ([FORMAT.md › MatCloud](FORMAT.md#matcloud)): on a MatCloud with MatDo's module a **MatDo list** there (MatDo's app API at `<cloud>/api/v1/do` with the cloud's device token – teams, assignees, comments of others included; the desktop moves its copy once); on an older MatCloud the general sync with every record one item, on the desktop a local folder in the format that the cloud keeps the same on every device | yes | yes |
| **MatDo** | a self-hosted MatDo server through its app API `/api/apps/v1` ([MATDO-API.md](MATDO-API.md)); sign-in in the browser, no key copied by hand | yes | yes |

A person can have several lists (e.g. "Privat" in MatCloud, "Firma" on a MatDo server) and switches between them in the title bar (desktop) or in the
list switcher (iOS). **Ids** are strings: a GUID in folder and cloud lists, MatDo's number as text in a MatDo list.

## What the apps do (v1)

- **Quick add** with MatDo's parser (German and English: dates, times, repetition, `#Projekt`, `/Abschnitt`, `@label`, `p1`–`p4`, `{Frist}`, the
  keywords of the person): the parser is MatDo's, the package **MatDo.Domain** (MatDo `src/MatDo.Domain`, NuGet from GitHub Packages; Swift: MatDo for
  iOS has a port that passes MatDo.Domain's fixtures). A MatDo list
  asks its server (`POST tasks/quick`, `POST parse`), so the server's keywords and parser are the truth there.
- Views like MatDo: **Eingang**, **Heute** (with overdue), **Demnächst** (next 14 days), **Projekte** with **Abschnitten** and **Unteraufgaben**,
  **Labels**, **Filter/Suche**, **Erledigt** (history of check-offs).
- **A project as a list, a board or a calendar** (decided 10.12.2026): the view is a field of the project (`view`, [FORMAT.md › Project](FORMAT.md#project)),
  chosen at the top of the project's page and so the same on every device and for every member – as Todoist does it; in MatDo everyone who sees the
  project may switch it (not only who may manage it). The month or week of the calendar is each device's.
  - **Board (Kanban)**: a column per section plus "Ohne Abschnitt"; a card is a task of its own (date, priority, labels, its sub-tasks counted).
    Dragged into another column it gets that section (its sub-tasks along; a sub-task becomes a task), within a column the order; a new task
    straight in a column, a new column is a new section.
  - **Calendar**: a month or a week of the project's tasks by their due date; the later dates of a repeating task are shown dimmed (rolled forward
    by MatDo's rule; a rule that counts from the check-off has none) but not moved. A task dragged onto a day gets that day and keeps its time and
    repetition – a repeating task moves only this date (as `Schedule.resolve` on the iPhone and MatDo's `SetDueAsync`); dropped on "Ohne Datum"
    it loses date, time and repetition. A day tapped adds a task on that day; the tasks without a date stand in a strip.
  - The calendar's arithmetic is one piece in three ports: MatDo `Services/ProjectCalendar.cs`, MatDo `MatDo.Core/Business/ProjectCalendar.cs`,
    the iPhone's port in `Apps/MatDo` – change all of them.
- A task: title, description, due date + time + repetition, deadline, priority p1–p4, labels, project/section, parent, comments, history of
  check-offs. Checking off a repeating task moves it to its next date (MatDo's `Recurrence.NextDue`).
- Teams exist only in MatDo: a MatDo list shows team projects, the assignee, and lets a person assign a member.
- **Reminders**: the desktop shows a notification at the time of a task (tray app); iOS schedules local notifications for the tasks with a time.
- **Offline**: folder lists and a mirrored cloud list work offline by nature (the cloud catches up). A MatDo list – also the MatCloud list on a
  MatCloud with MatDo's module – keeps the last state on the device and queues changes (each with a `clientId`, so a retry never makes a task twice)
  until the server is reached again.

## Conflicts

Nothing is locked and nothing is overwritten silently. Every client keeps the version of a record it loaded (the **base**). When a save meets a newer
version (a folder file with another `revision`, a cloud push that lost, a MatDo answer newer than the base), the client **merges per field**: what this
save changed wins, every other field comes from the newer version; only when both changed the same field the later change wins. Comments and
check-offs (`comments`, `completions`) are merged by their ids.

In the MatCloud list a device **reads before it sends** ([FORMAT.md › MatCloud](FORMAT.md#matcloud)): an old state never goes over what others changed while
the device was offline or signed out.

- **Signed in again** with the same account, the bases are still known: what changed on both sides is merged per field.
- **Without a base** (another account, the list added again, `mirror.json` lost) nobody knows who changed what. The later version of a record counts as a
  whole; only comments, check-offs and sections of both sides are kept.
- **A deletion meets a change**: the later one wins. A file removed by hand says no time: it deletes the record only when nobody changed it since, and never
  the inbox.
- **MatCloud knows less than the device** (its data was deleted there, an older backup is back): what is here stays and goes up again.
- **An older copy of the folder is back** (a backup, a sync program): nothing in it counts as a change or a deletion, the later versions take its place.
- **What is left**, because MatCloud compares nothing but the time: a change that reaches it just between the reading and the sending of another device is
  only safe when it is the later one. And that MatCloud was set back shows only while its highest revision is below the one the device has read: when others
  sent enough before the device is back, it notices with its next sign-in.

## Pieces and where they are built

| Piece | Repository | Branch |
|---|---|---|
| MatDo desktop | `Real-TTX/MatDoDesktop` (this) | `dev` → `main` |
| MatDo for iPhone and iPad | `Real-TTX/MatDoMobile`, `ios/` | `dev` → `main` |
| App API + browser sign-in of devices | `Real-TTX/MatDo` | `feature/app-api` |
| App id `do` (contract 1.26.0) | `Real-TTX/MatCloud` | `register-matdo` |
| MatDo's module in MatCloud (`/api/v1/do`, `legacy-ids`) | `Real-TTX/MatDo` (`MatDo.CloudModule`), `Real-TTX/MatCloud` | PR MatCloud#7 |

Accent **#D03D33** (MatDo's red); the mark is MatDo's (`MatDo/docs/logo/matdo-mark.svg`) – one mark for the task family (MatDo, MatDo desktop,
MatDo for iPhone), as MatPhoto, MatPhoto and the MatPhoto iOS app share one.
