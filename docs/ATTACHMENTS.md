# Attachments

Files hung on a task: a PDF of a quote, a photo of the broken tap, a screenshot. This note says what MatDo keeps, where, and what each kind of list can
do today (15.12.2026).

## What there is today

| Where | Attachments |
|---|---|
| **MatDo server** (`../MatDo`, `MatDo.Domain`, `/api/apps/v1`) | **None.** No table, no field in the task record, no call in the app API, no storage. Its pages have no attachments either. |
| **MatDo.Domain** (`TaskItem`) | No field. Unknown fields are kept (`FORMAT.md`), so a later `attachments` of the server survives this client. |
| **MatCloud** (`do`, contract 1.32.0) | The general sync carries JSON items only. The Drive (`DriveContract`) takes files, but only for MatDrive and its guests, the office apps, MatSync and MatPdf (`DriveContract.GuestApps`), not for `do`. |
| **Folder / NAS list** | This note: built here. |

## Folder and NAS lists

The files are the truth – the attachments of a task are the files in **one folder of the list per task**:

```
Anhänge/7c0a1b2c-…/Angebot Becker.pdf        an attachment of the task 7c0a1b2c-… (its own name)
Anhänge/7c0a1b2c-…/Foto (2).jpg              a second "Foto.jpg" of the same task gets a number
.thixdo/trash/<yyyy-MM-dd HHmmss>/Anhänge/7c0a1b2c-…/Foto.jpg     a removed attachment
```

- The folder is named after the task's **id**, not its name: a task is renamed, moved to another project and completed (its file moves to `Erledigt/`)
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

Checked in the business layer (`AttachmentRules`), the UI only shows the message:

- **At most 25 MB per file** (a NAS share is not a file server for videos; a mail takes about as much), at most **50 attachments per task**.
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

The server has no attachments, so **a MatDo list takes none** (the tab says so). What the server would need (MatDo `docs/APP-API.md`, then raised here):

- A table `TaskAttachment` (task, name, size, content type, stored key, created by/at, soft delete), the bytes in a volume of the stack
  (`/data/attachments/<user>/<id>`), counted per person; the same limits as above, checked by the server.
- In the feed a field of the task: `attachments: [ { id, name, size, contentType, createdAt, createdBy } ]` (raising the task's `UpdateDate`, so other
  devices see it). `MatDo.Domain` gets the record `TaskAttachment` and the field (merge by id, like comments).
- `POST tasks/{id}/attachments` (multipart, `clientId` for the offline queue) → the task; `GET attachments/{id}` (the bytes, ranges); `DELETE
  attachments/{id}` → the task; `GET me` names the feature `attachments` and the limits. The pages of MatDo show and take them too.
- This client: `MatDoSource` lists the field, opens an attachment by downloading it into the cache of the list, and offers the tab when `me` names the
  feature. Offline: an upload waits in the queue like a comment.

## Questions for the owner

- The folder by **id** (stable, but not readable in Explorer) – or a readable folder beside the task (`Aufgaben/Haus/Rasen mähen/`), which has to move
  with every rename, move and check-off?
- 25 MB per file and 50 per task – right?
- MatCloud: `do` into the Drive, or an own file area of the app?
- The server part (table, API, pages, iPhone app): build it now?
