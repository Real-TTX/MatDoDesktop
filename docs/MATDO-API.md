# MatDo as a list: the app API

ThixDo (desktop and iOS) opens a **MatDo** server as a list through MatDo's API for apps, **`/api/apps/v1`** – beside the webhook (`/api/v1/webhook`)
and the routes of MatDo's own pages (`/api/app/*`, cookie). The bodies are **ThixDo's format** ([FORMAT.md](FORMAT.md)): a task from MatDo and one
from a folder list are the same thing for ThixDo. Ids are MatDo's numbers as strings (`"47"`). MatDo documents the same API in `docs/APP-API.md`.

## Access: sign-in in the browser

Each device signs in in the browser – nobody copies a key (like MatPhoto, MatPaper, MatBill; MatKit's `DeviceSignIn` speaks it):

1. `POST device/start` (no token) `{ "client": "thixdo" | "thixdo-ios", "deviceName": "ANNA-PC" }` →
   `{ "deviceCode", "userCode": "WXYZ-1234", "verificationUrl": "https://do.example/Account/Apps/Link?code=WXYZ-1234", "interval": 3, "expiresIn": 600 }`.
   A MatDo without this API answers 404: the app says the server needs an update.
2. The app shows `userCode` and opens `verificationUrl`. The person signs in to MatDo as always (password or MatIdentity), compares the code and
   allows (or denies) the device **for their own account** – any person, not only administrators: tasks are personal.
3. Meanwhile the app polls `POST device/poll` `{ "deviceCode" }` every `interval` seconds: `428 { "error": "authorization_pending" }` while waiting,
   `200 { "token": "mdo_…", "accountName": "Anna" }` exactly once, `400 { "error": "access_denied" | "expired_token" }` when denied, expired or
   fetched already. Rate limited.

The device then appears in MatDo under *Einstellungen › Verbundene Apps* (`/Account/Apps`: client, device name, created, last used, „Trennen“).
Signing in the same client and device name again replaces its old token. MatDo keeps only a SHA-256 of the token. A removed device, a deactivated
person or a revoked token answers **401** – the app signs that list out. Every call: `Authorization: Bearer mdo_…`.

Errors: `{ "error": "<code>", "message": "<sentence in the person's language>", "field": "<name>"? }`. A project or task the person may not see
answers **404** (never 403: no hint that it exists). Validation: **422** with `field`.

## Calls

| Call | Answer |
|---|---|
| `GET me` | `{ "id", "name", "email", "timeZone", "language", "today": "2026-12-09", "keywords": { … as Settings }, "features": ["quick", "parse", "teams", "comments", "events"] }` |
| `GET changes?since=<cursor>` | the changes after the cursor – see below |
| `GET tasks/completed?before=<moment>&limit=100` | completed tasks older than what `changes` carries, newest first |
| `POST projects` `{ Project }` · `PATCH projects/{id}` · `DELETE projects/{id}` | a project; `DELETE` with its tasks (soft delete as in MatDo); the inbox cannot be deleted (`409 inbox`) |
| `POST projects/{id}/sections` `{ name }` · `PATCH sections/{id}` · `DELETE sections/{id}` | sections (their tasks keep the project, lose the section) → the project |
| `POST labels` · `PATCH labels/{id}` · `DELETE labels/{id}` | labels |
| `POST tasks` `{ Task, "clientId": "<uuid>" }` | a task from fields → the task. The same `clientId` twice gives the same task (offline queues retry) |
| `POST tasks/quick` `{ "text", "projectId"?, "sectionId"?, "parentId"?, "dueDate"?, "clientId"? }` | the quick add of the server (its parser, the person's keywords; defaults lose against the text, as in MatDo's dialog) → the task |
| `POST parse` `{ "text" }` | what the parser reads, for live marks: `{ "content", "dueDate", "dueTime", "recurrence", "recurrenceText", "priority", "projectId", "projectName", "sectionId", "sectionName", "labels": [names], "deadlineDate", "description", "marks": [ { "start", "length", "kind" } ] }` |
| `PATCH tasks/{id}` | changes only the fields in the body (`null` clears); `labels` = the full list of label ids; `labelNames` = names (new ones made when the person lets MatDo make labels); `projectId`/`sectionId`/`parentId` move (sub-tasks along) → the task |
| `POST tasks/{id}/complete` · `POST tasks/{id}/reopen` | through `TaskService.CompleteAsync`/`ReopenAsync` (history, repetition, rotation, sub-tasks) → the task as it is now (a repeating one with its next date) |
| `DELETE tasks/{id}` | with its sub-tasks → 204 |
| `POST tasks/reorder` `{ "ids": [ … ] }` | the order within one list → 204 |
| `POST tasks/{id}/comments` `{ "text" }` · `DELETE tasks/{id}/comments/{commentId}` | comments → the task |
| `GET projects/{id}/members` | the members of a team project `[ { "id", "name" } ]` (for the assignee) |
| `GET events` | Server-Sent Events: `event: changed` whenever a project or task the person sees changed elsewhere (MatDo's `LiveService`), a ping every 25 s |

Every change through this API goes the way of MatDo's pages (the same services, `LiveService.TasksChangedAsync`, the stamp), so an open MatDo window
shows it at once; the source of a task made here is `App` (desktop) or `Mobile` (iOS client).

## The change feed

`GET changes` without `since` (or with an unusable cursor) answers everything: `{ "full": true, "projects": [ … ], "labels": [ … ], "tasks": [ … ],
"settings": { … }, "deleted": [], "cursor": "…" }` – all projects and labels the person sees, all open tasks and the tasks completed in the last
30 days. With `since` it answers what changed after the cursor (`full: false`): records whose `updatedAt` is newer, and `deleted`
(`[ { "kind": "task" | "project" | "label", "id" } ]`) for soft-deleted ones. When the person sees other projects than at the cursor (shared or taken
away in a team), the answer is `full: true` again – the client replaces its state. The cursor is opaque for the client (MatDo: the time it read,
a little before, and a hash of the visible project ids); a record may come twice, the client keeps the newer `revision`.

`revision` = the ticks of MatDo's `UpdateDate`; a change of a task's labels, comments or check-offs raises the task's `UpdateDate`.

A client syncs at the start, every 30 s while it is open (or at once on an `events` message), and after each of its own changes.
