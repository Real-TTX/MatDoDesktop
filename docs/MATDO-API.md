# MatDo as a list: the app API

MatDo (desktop) and the iPhone app MatDo open a **MatDo** server as a list through MatDo's API for apps, **`/api/apps/v1`** – beside the webhook (`/api/v1/webhook`)
and the routes of MatDo's own pages (`/api/app/*`, cookie). The bodies are **MatDo's format** ([FORMAT.md](FORMAT.md)): a task from MatDo and one
from a folder list are the same thing for MatDo. Ids are MatDo's numbers as strings (`"47"`). MatDo documents the same API in `docs/APP-API.md`.

## Access: sign-in in the browser

Each device signs in in the browser – nobody copies a key (like MatPhoto, MatPaper, MatBill; MatKit's `DeviceSignIn` speaks it):

1. `POST device/start` (no token) `{ "client": "matdo" | "matdo-ios", "deviceName": "ANNA-PC" }` →
   `{ "deviceCode", "userCode": "WXYZ-1234", "verificationUrl": "https://do.example/Account/Apps/Link?code=WXYZ-1234", "interval": 3, "expiresIn": 600 }`.
   A MatDo without this API answers 404: the app says the server needs an update.
2. The app shows `userCode` and opens `verificationUrl`. The person signs in to MatDo as always (password or MatIdentity), compares the code and
   allows (or denies) the device **for their own account** – any person, not only administrators: tasks are personal.
3. Meanwhile the app polls `POST device/poll` `{ "deviceCode" }` every `interval` seconds: `428 { "error": "authorization_pending" }` while waiting,
   `200 { "token": "mdo_…", "accountName": "Anna" }` exactly once (`accountName` = the display name), `400 { "error": "access_denied" }` when denied,
   `400 { "error": "expired_token" }` when expired (10 minutes), unknown or fetched already. Every error also has a `message`. Rate limited (start and poll
   together 30 a minute per address; every other call 600 a minute per token; over it `429 { "error": "rate_limited" }`).

The device then appears in MatDo under *Einstellungen › Verbundene Apps* (`/Account/Apps`: client, device name, created, last used, „Trennen“).
Signing in the same client and device name again replaces its old token. MatDo keeps only a SHA-256 of the token. A removed device, a deactivated
person or a revoked token answers **401** `{ "error": "unauthorized" }` – the app signs that list out. Every call: `Authorization: Bearer mdo_…`. A change of
the password does not disconnect the apps; „Trennen“ does.

Errors: `{ "error": "<code>", "message": "<sentence in the person's language>", "field": "<name>"? }`. A project or task the person may not see
answers **404** `not_found` (never 403: no hint that it exists); an id in a body that names nothing the person sees is **422** with that `field`.
Validation: **422** `invalid` with `field`. A project the person sees but may not manage (a team project of which they are no owner) answers **403**
`forbidden` to `PATCH`/`DELETE`; a reopen that cannot be taken back (a repeating task moved since) **409** `cannot_reopen`; a body that is no JSON
object **400** `invalid_body`. Ids may be sent as strings or numbers; field names are read without regard to case.

## Calls

| Call | Answer |
|---|---|
| `GET me` | `{ "id", "name", "email", "timeZone", "language", "today": "2026-12-09", "keywords": { … as Settings }, "features": ["quick", "parse", "teams", "comments", "events", "attachments", "duration"], "limits": { "attachmentBytes", "attachmentsPerTask", "attachmentBytesPerPerson" } }` (a MatDo without `attachments` takes none: the tab says so; one without `duration` keeps neither `durationMinutes` nor `plannedAt`: no length and no timeline are offered) |
| `GET changes?since=<cursor>` | the changes after the cursor – see below |
| `GET tasks/completed?before=<moment>&limit=100` | completed tasks older than what `changes` carries, newest first |
| `POST projects` `{ Project }` · `PATCH projects/{id}` · `DELETE projects/{id}` | a project (201 when made; `sections` in the body of `POST` are made with it, as names or `{ name, sortOrder }`; `teamId` is read only; `view` – `list`, `board`, `calendar` – may be changed by everyone who sees the project, a `PATCH` with only `view` is never 403); `DELETE` with its tasks (soft delete as in MatDo) → 204; the inbox cannot be renamed, moved, archived or deleted (`409 inbox`) |
| `POST projects/{id}/sections` `{ name }` · `PATCH sections/{id}` · `DELETE sections/{id}` | sections (their tasks keep the project, lose the section) → the project |
| `POST labels` · `PATCH labels/{id}` · `DELETE labels/{id}` | labels (201 when made, 204 for `DELETE`; one word: spaces become `-`; a name the person has already is 422 `name`) |
| `POST tasks` `{ Task, "clientId": "<uuid>" }` | a task from fields → 201 the task. The same `clientId` of the same person again gives the same task (200; offline queues retry); 404 when that task was deleted meanwhile |
| `POST tasks/quick` `{ "text", "projectId"?, "sectionId"?, "parentId"?, "dueDate"?, "dueTime"?, "clientId"? }` | the quick add of the server (its parser, the person's keywords; defaults lose against the text, as in MatDo's dialog; `dueTime` – a free time of the timeline – counts with `dueDate` and only while the text names no day of its own) → 201 the task; `clientId` as for `POST tasks` |
| `POST parse` `{ "text" }` | what the parser reads, for live marks: `{ "content", "dueDate", "dueTime", "durationMinutes", "recurrence", "recurrenceText", "priority", "projectId", "projectName", "sectionId", "sectionName", "labels": [names], "deadlineDate", "description", "marks": [ { "start", "length", "kind" } ] }` |
| `PATCH tasks/{id}` | changes only the fields in the body (`null` clears); `labels` = the full list of label ids; `labelNames` = names (new ones made when the person lets MatDo make labels; alone they are the full list, with `labels` they add to it); only the person's own labels are named and set (those other team members put on a shared task stay); `projectId`/`sectionId`/`parentId` move (sub-tasks along) → the task |
| `POST tasks/{id}/complete` · `POST tasks/{id}/reopen` | through `TaskService.CompleteAsync`/`ReopenAsync` (history, repetition, rotation, sub-tasks) → the task as it is now (a repeating one with its next date) |
| `DELETE tasks/{id}` | with its sub-tasks → 204 |
| `POST tasks/reorder` `{ "ids": [ … ] }` | the order within one list → 204 |
| `POST tasks/{id}/comments` `{ "text" }` · `DELETE tasks/{id}/comments/{commentId}` | comments → the task |
| `POST tasks/{id}/attachments?name=<file name>` (the bytes as the body, `application/octet-stream`) · `GET attachments/{id}` · `DELETE attachments/{id}` | attachments ([ATTACHMENTS.md](ATTACHMENTS.md)) → 201 the task with them · the bytes · the task. 413 `too_large`, 422 `name` (a program), `body` (empty), `attachments` (50 already), 507 `quota` (1 GB a person), 403 for another person's attachment. Never queued offline: an upload and a download need the connection. A download goes into the cache of the list on this computer (`attachments/<id>/<name>` beside `index.json`) and is opened from there |
| `GET projects/{id}/members` | the members of a team project `[ { "id", "name" } ]` (for the assignee) |
| `GET events` | Server-Sent Events: `event: changed` whenever a project or task the person sees changed elsewhere (MatDo's `LiveService`), a ping every 25 s |

Every change through this API goes the way of MatDo's pages (the same services, `LiveService.TasksChangedAsync`, the stamp), so an open MatDo window
shows it at once; the source of a task made here is `App` (desktop) or `Mobile` (the iPhone app, client `matdo-ios`; `matdo-ios`, its name before, counts too).

`marks` of `parse`: `kind` is `date`, `time`, `duration`, `recurrence`, `project`, `section`, `label`, `priority`, `deadline` or `description`; positions count UTF-16 units.

## The change feed

`GET changes` without `since` (or with an unusable cursor) answers everything: `{ "full": true, "projects": [ … ], "labels": [ … ], "tasks": [ … ],
"settings": { … }, "deleted": [], "cursor": "…" }` – all projects and labels the person sees, all open tasks and the tasks completed in the last
30 days. With `since` it answers what changed after the cursor (`full: false`): records whose `updatedAt` is newer, and `deleted`
(`[ { "kind": "task" | "project" | "label", "id" } ]`) for soft-deleted ones; `settings` comes every time. A project made or deleted is an ordinary
change. When the person sees other projects than at the cursor (shared or taken away in a team), the answer is `full: true` again – the client replaces
its state; so is a cursor older than 25 days (MatDo removes what was deleted 30 days ago). The cursor is opaque for the client (MatDo: the time it read,
a little before, and a hash of the visible project ids); a record may come twice, the client keeps the newer `revision`. A task another member moves into
a project the person cannot see is no deletion: it stays in the client until a full answer.

`revision` = the ticks of MatDo's `UpdateDate`; a change of a task's labels, comments or check-offs raises the task's `UpdateDate`, a change of a
project's sections the project's. `updatedBy` is the display name of the person who saved it last (MatDo keeps no device per record). The inbox is
named in the person's language ("Eingang" / "Inbox"). A task's `labels` are the person's own labels only.

A client syncs at the start, every 30 s while it is open (or at once on an `events` message), and after each of its own changes.

## On a MatCloud: the MatCloud list

A MatCloud with MatDo's module (MatDesign `docs/PRODUCT-MODULES.md` section 4; MatDo `docs/APP-API.md`) serves the **same API** for the account's
MatCloud list – the same calls, bodies, errors and change feed, `events` (SSE), `tasks/quick`, `parse` and teams included. Only the access differs:

| | MatDo server | MatCloud with MatDo's module |
|---|---|---|
| Base | `<MatDo>/api/apps/v1` | `<cloud>/api/v1/do` |
| Token | the device token of MatDo's sign-in in the browser (`mdo_…`) | the device token this computer already has for MatCloud's app `do` (the MatCloud connection, the same `CloudClient` uses) |
| Headers | `Authorization: Bearer …` | `Authorization: Bearer …` and **`X-MatCloud-Protocol: 1`** on every request (MatCloud's device routes refuse a request without it) |
| Sign-in | `device/start`, `device/poll` | none here: the sign-in is MatCloud's (Einstellungen › MatCloud) |
| 401 | the list is signed out | the device token is no longer valid: the **cloud connection** is signed out |
| 403 | a team project the person may not manage | also: the app `do` is switched off for the account |
| Errors | `{ "error", "message", "field"? }` | MatDo's endpoints the same; MatCloud's own guard in front of them `{ "message", "field"? }` (German) – the client reads both |

`GET me` tells whether the module is there: **200** with MatDo's `me`, **404** or **401** (a MatCloud before the module answers every unknown address so, whatever the token) on a MatCloud without it (the list stays mirrored through the general
sync, [FORMAT.md › MatCloud](FORMAT.md#matcloud)). One more call exists for the move of the list:

| Call | Answer |
|---|---|
| `GET legacy-ids` | `[ { "kind": "project" \| "section" \| "label" \| "task", "old": "<key of the general sync>", "id": "<MatDo's id>" } ]` – the old keys of the records MatCloud moved from its general sync into MatDo; empty when nothing moved, and after 90 days |

MatCloud moves an account's items at the account's first request to `/api/v1/do/…`, so a client calls `me` first, then `legacy-ids`. MatDo's web
pages of the list are `<cloud>/Do/` („In MatDo öffnen“). In code: `MatDoEndpoint.MatCloud` (`MatDoClient`, `MatDoSource`), `CloudListMove`.
