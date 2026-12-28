# Attachments

Files hung on a task: a PDF of a quote, a photo of the broken tap, a screenshot. This note says what MatDo keeps, where, and what each kind of list can
do (15.12.2026).

## Where they are

| Where | Attachments |
|---|---|
| **Folder / NAS list** | The files of `Anhänge/<task id>/` (below). |
| **MatDo server** (`../MatDo`, `/api/apps/v1`) | Since MatDo.Domain 1.3.0 / module 1.2.0: a table, the bytes in its database, the field `attachments` of a task, its calls (below). |
| **MatDo.Domain** (`TaskItem`) | 1.3.0: `TaskAttachment` (`id, name, size, contentType, createdAt, createdBy, createdById`) and `TaskItem.Attachments` – null and not written when there are none, so a folder list's files keep their JSON; merged by id like comments. `AttachmentRules` holds the limits for every list. |
| **MatCloud** (`do`, contract 1.32.0) | Not yet. The general sync carries JSON items only. The Drive (`DriveContract`) takes files, but only for MatDrive and its guests, the office apps, MatSync and MatPdf (`DriveContract.GuestApps`), not for `do`. |

## Folder and NAS lists

The files are the truth – the attachments of a task are the files in **one folder of the list per task**:

```
Anhänge/7c0a1b2c-…/Angebot Becker.pdf        an attachment of the task 7c0a1b2c-… (its own name)
Anhänge/7c0a1b2c-…/Foto (2).jpg              a second "Foto.jpg" of the same task gets a number
.thixdo/trash/<yyyy-MM-dd HHmmss>/Anhänge/7c0a1b2c-…/Foto.jpg     a removed attachment
```

- The folder is named after the task's **id**, not its name (the owner's decision, 16.12.2026 – no readable folder beside the task): a task is renamed, moved to another project and completed (its file moves to `Erledigt/`)
  without its attachments moving. The id is in the task's file; the attachments keep the name they came with (made safe like every name of the
  list, `LibraryLayout.SafeName`). A task whose id is no safe folder name (letters, digits, `-`, `_`; a file written by hand) takes no attachments.
- **No field in the task record.** What lies in the folder is attached – also a file somebody put there by hand or with Explorer / Finder. Two computers
  that attach at the same moment never conflict (two files), nothing has to be merged.
- Adding writes the file under a temporary name (`.tmp-…`) and renames it when every byte is there; then a journal line of this computer:
  `{"c":"Saved","p":"Anhänge/<id>/<name>","i":"<task id>","s":"Anhang hinzugefügt"}`. Removing moves the file into the trash of the list
  (`"c":"Deleted"`, `"s":"Anhang entfernt"`). The other computers see the line and show the attachment (their task page refreshes); the history of
  the task lists both with the file name.
- Deleting a task moves the attachment folders of the task and its sub-tasks into the same trash folder as their records.
- Files starting with `.` and unfinished `.tmp-` files are not attachments (the scan of records never looks into `Anhänge/`).

### Limits

The same for every list – `AttachmentRules` of MatDo.Domain, checked in the business layer (`AttachmentService`, sentences `AttachmentText`) and again by MatDo; the UI only shows the message:

- **At most 25 MB per file** (a NAS share is not a file server for videos; a mail takes about as much), at most **50 attachments per task**; on a
  MatDo server at most **1 GB per person** (507 `quota`).
- **No programs or scripts** (`.exe .msi .msix .appx .bat .cmd .com .scr .pif .ps1 .psm1 .vbs .vbe .js .jse .wsf .wsh .hta .cpl .msc .lnk .url .reg .dll .sys .jar
  .app .pkg .dmg .command .sh .appimage .apk`): a task list shared on a NAS should not hand programs from one computer to the next.
  A file of that kind put into the folder by hand is listed, but MatDo does not open it – it can only be saved somewhere else.
- No empty name, no folder.

### On the task page

A tab **Anhänge** (`Attachments`) between Kommentare and Verlauf: each file with its size and when it came, **Öffnen** (the system's program for it),
**Speichern unter …** (a copy somewhere else), **Entfernen** (into the trash of the list, after a question). Below: **Datei anhängen …** (the system's
dialog, several files at once) and **Einfügen** (files copied in Explorer / Finder, or a picture from the clipboard as `Bild <date>.png`). Files dropped
anywhere on the task page attach to it, and Strg+V / ⌘V on the page (outside a text field) pastes them. A new task gets attachments once it is saved.
Several files: the ones that fit are attached, the page names the others and why.

## MatCloud list

The MatCloud list is a local folder mirrored record by record (`CloudRecordMirror`); attachments in its folder would stay on this computer. Until the
cloud carries them, **the MatCloud list takes no attachments** (the tab says why). The way there (a change of MatCloud, not of this repository):

1. `do` among the `GuestApps` of the Drive contract (or an own file area of the app in MatCloud).
2. The files of a task in the Drive under `MatDo/Anhänge/<task id>/<name>` – the same layout as a folder list –, uploaded through `Uploads` (pieces),
   counted against the account's one storage (`MatCloud-Tarife`).
3. The mirror lists the folder of a task when its page opens, downloads an attachment when it is opened, deletes go into the Drive's trash.

## MatDo server

Built 15.12.2026 (MatDo `docs/APP-API.md`, `CLAUDE.md` › Attachments):

- **Data:** `matdo."TaskAttachment"` (task, author, name, type by its extension, size, soft delete) and `"TaskAttachmentContent"` (the bytes, apart so a list
  never loads them). The bytes are in the **database**: the standalone MatDo and MatCloud's module keep them without a volume of their own, and a backup
  of the database has them. A removed attachment loses its bytes at once, the row goes with the housekeeping after 30 days.
- **Rules:** the limits above, checked by the server (`AttachmentService`); a name is made safe; every person who sees the task sees and downloads its
  attachments, **only the person who added one removes it** (as comments; 403). The GDPR export names the files, the erasure goes by the cascade of the person.
- **API for apps:** `POST tasks/{id}/attachments?name=` with the bytes as the body (as MatCloud's Drive takes a file) → 201 the task; `GET attachments/{id}`
  the bytes, always as a download (`attachment`, `nosniff`, a sandbox CSP; a page, SVG or script as `application/octet-stream`); `DELETE attachments/{id}`
  → the task. The field `attachments` of a task in the feed (a change raises the task), `me.features` names `attachments`, `me.limits` the sizes.
  Errors: 413 `too_large`, 422 `name` / `body` / `attachments`, 507 `quota`, 403 `forbidden`, 404.
- **MatDo's pages:** the task page has a section **Anhänge** (download, remove after the question; *Datei anhängen*, files dropped on the page or pasted
  – `js/attachments.js` sends them one by one; without the script the form posts them).
- **This app:** `MatDoSource` lists the field of the task; Öffnen downloads an attachment once into the cache of the list on this computer
  (`attachments/<id>/<name>` beside its `index.json`) and opens it from there; Entfernen is offered only for one's own. **An upload and a download need
  the connection** (not queued: 25 MB do not belong into `queue.json`), a task made offline (`local-…`) takes files once it reached MatDo. A MatDo whose
  `me` does not name `attachments` (older) takes none – the tab says so.

## Open

- MatDo for iPhone (`MatDoMobile`) does not show or take attachments yet: the API is there.
- MatCloud: the module 1.2.0 carries the pages and the API under `/Do` and `/api/v1/do`, but its bytes are in MatDo's schema and do not count against
  the account's storage (`MatCloud-Tarife`) – MatCloud has to take module 1.2.0 and decide that.
- The MatCloud **list** of this app (the general sync): see above.
