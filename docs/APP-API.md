# The API for apps (ThixDo)

MatDo serves the API that the apps **ThixDo** (desktop, Avalonia) and **MatDo for iPhone** (SwiftUI, MatKit) code against to open a MatDo server as a task list:
`<MatDo>/api/apps/v1/`. The contract is ThixDo's `docs/MATDO-API.md` (the bodies are ThixDo's `docs/FORMAT.md`); this note says how MatDo implements it.
It stands beside the webhook (`/api/v1/webhook`), the routes of MatDo's own pages (`/api/app/*`, cookie) and the platform contract (`/api`).

## Signing in a device

1. The app calls `POST device/start` `{ "client": "thixdo" | "matdo-ios", "deviceName": "ANNA-PC" }` (no token) and gets
   `{ deviceCode, userCode: "WXYZ-1234", verificationUrl: "<MatDo>/Account/Apps/Link?code=WXYZ-1234", interval: 3, expiresIn: 600 }`. The address is the public
   address of MatDo (`MAT_PUBLIC_URL`, else the one of System, else the request's). A MatDo without this API answers 404.
2. The app shows the code and opens the address. The page is behind MatDo's sign-in (password or MatIdentity – both come back to the page with the code);
   the person sees the app, the device name and the code and chooses **Erlauben** or **Ablehnen** – for their own account, any person, not only administrators.
   Without a code (or an old one) the page asks for it (case and dash do not matter).
3. The app polls `POST device/poll` `{ deviceCode }` every `interval` seconds, exactly as MatKit's `DeviceSignIn` reads it:
   **428** `{ error: "authorization_pending", message }` while waiting, **200** `{ token, accountName }` once (the display name), **400**
   `{ error: "access_denied", message }` when denied, **400** `{ error: "expired_token", message }` when expired (10 minutes), unknown, fetched already or the
   person was switched off meanwhile.

The token (`mdo_…`, 32 random bytes) is a bearer token for `/api/apps/v1` only – never for the pages, and the cookie of the browser is never accepted here. MatDo
keeps only its SHA-256 (and the SHA-256 of the device code). A new sign-in of the same person, client and device name replaces the old device (its token stops).
**Einstellungen › Verbundene Apps** (`/Account/Apps`) lists the devices with the app, created and last used, and **Trennen** ends one at once. A disconnected
device, a deleted or switched-off person or an unknown token answers **401** `{ error: "unauthorized", message }` (the token cache of 20 s is dropped by every
disconnect, every change of a person and an erasure). A change of the password does not disconnect the apps (as in MatPhoto); "Trennen" does.

Rate limits: the sign-in (start and poll together) 30 a minute per address, every other call 600 a minute per token; over it **429**
`{ error: "rate_limited", message }`.

## Errors

JSON `{ "error", "message", "field"? }`, the message in the person's language (account, else `Accept-Language`). What the person may not see is **404**
`not_found` (never 403 for that: no hint that it exists); a value that does not fit **422** `invalid` with `field` (an id in a body that names nothing the person
sees, too: `projectId`, `sectionId`, `parentId`, `labels`, `assigneeId`); a project the person sees but may not manage (a team project whose owner they are not)
**403** `forbidden`; the inbox **409** `inbox`; a reopen that cannot be taken back **409** `cannot_reopen`; a body that is no JSON object **400**
`invalid_body`. Answers carry `Cache-Control: no-store`; MatDo's status pages never answer here.

## Calls

| Call | Answer |
|---|---|
| `GET me` | `{ id, name, email, timeZone, language, today, keywords, features: ["quick","parse","teams","comments","events","teamAdmin","rotation","reorder","attachments","duration"], limits: { attachmentBytes, attachmentsPerTask, attachmentBytesPerPerson } }` (`teamAdmin`: the calls of `teams…`; `rotation`: the field `rotation` of a task; `reorder`: `tasks/reorder`; `attachments`: the calls of attachments, `limits` their sizes; `duration`: the fields `durationMinutes` and `plannedAt` of a task and `dueTime` of the quick add) |
| `GET legacy-ids` | `[{ kind: "project"\|"section"\|"label"\|"task", old, id }]`: the keys the person's records had in the store their list was moved from (MatCloud's general sync of `do`, MatDesign docs/PRODUCT-MODULES.md section 5), with their MatDo ids as strings; a client renames its local copy once and replays what it had not sent yet. Empty when nothing was moved, and after 90 days |
| `GET changes?since=<cursor>` | the change feed (below) |
| `GET tasks/completed?before=<ISO moment>&limit=100` | completed tasks completed before the moment (default now), newest first, at most 500 |
| `POST projects` `{ name, color?, parentId?, teamId?, isFavorite?, isArchived?, sortOrder?, view?, sections?: ["Planung" \| { name, sortOrder }] }` | 201 the project (personal, or of a team of the person: `teamId`, else 422 `teamId`). A name is unique (case-insensitive, archived projects count) among the person's personal projects, and among the projects of a team for a team project (422 `name`, also for `PATCH` with a new name or team); two `sections` of one name are 422 `sections` |
| `PATCH projects/{id}` · `DELETE projects/{id}` | the project · 204 (soft delete with its tasks and sections; a webhook that sent there goes to the inbox). The inbox keeps its name and cannot be moved, archived, given to a team or deleted (409 `inbox`). Only the owner or an owner of its team (403). `teamId` (one of the person's teams, `null` = personal) moves the project as the page does: its tasks lose their assignee and rotation. **`view`** (`list`, `board`, `calendar`; `null` = `list`) is the one field every person who sees the project may change – a body with `view` and nothing a manager needs (`name`, `color`, `parentId`, `teamId`, `isFavorite`, `isArchived`, `sortOrder`) is never 403; a short name of a newer client (`^[a-z][a-z0-9-]{0,15}$`) is kept and the pages show the list for it, anything else is 422 `view` |
| `GET projects/{id}/members` | `[ { id, name } ]`, the members of a team project (`[]` for a personal one) |
| `POST projects/{id}/sections` `{ name, sortOrder? }` · `PATCH sections/{id}` `{ name?, sortOrder? }` · `DELETE sections/{id}` | the project (201 / 200 / 200); a deleted section's tasks stay in the project without a section. A section's name is unique in its project (case-insensitive, 422 `name`) |
| `POST labels` `{ name, color?, isFavorite?, sortOrder? }` · `PATCH labels/{id}` · `DELETE labels/{id}` | the label (201 / 200) · 204. A name is one word (spaces become `-`, a leading `@` goes), unique per person (422 `name`) |
| `POST tasks` `{ Task fields, clientId? }` | 201 the task; the same `clientId` (a uuid) of the same person again answers 200 with the same task (404 when it was deleted meanwhile) |
| `POST tasks/quick` `{ text, projectId?, sectionId?, parentId?, dueDate?, dueTime?, clientId? }` | 201 the task made by the quick add of the server (`QuickAddService`: its parser, the person's keywords and labels; the values sent are defaults that lose against the text; `dueTime` counts with `dueDate` and only while the text names no day of its own); `clientId` as above |
| `POST parse` `{ text }` | `{ content, dueDate, dueTime, durationMinutes, recurrence, recurrenceText, priority, projectId, projectName, sectionId, sectionName, labels, deadlineDate, description, marks: [ { start, length, kind } ] }` – `kind` is `date`, `time`, `duration`, `recurrence`, `project`, `section`, `label`, `priority`, `deadline`, `description` (positions in UTF-16 units, as the parser counts) |
| `PATCH tasks/{id}` | the task, see below |
| `POST tasks/{id}/complete` · `POST tasks/{id}/reopen` | the task as it is now, through `TaskService.CompleteAsync` / `ReopenAsync` (history, repetition, rotation, sub-tasks); a repeating task stays open with its next date |
| `DELETE tasks/{id}` | 204, with its sub-tasks (soft delete) |
| `POST tasks/reorder` `{ ids: [ … ] }` | 204; the order of one list (`sortOrder` 1, 2, …; ids the person does not see are left out; at most 2000) |
| `POST tasks/{id}/comments` `{ text }` · `DELETE tasks/{id}/comments/{commentId}` | the task; only one's own comment can be deleted |
| `POST tasks/{id}/attachments?name=<file name>` with the bytes as the body (`application/octet-stream`) · `GET attachments/{id}` · `DELETE attachments/{id}` | 201 the task with its `attachments` · the bytes (`Content-Disposition: attachment` with the name, `nosniff`; a page, SVG or script as `application/octet-stream`) · the task. ThixDo docs/ATTACHMENTS.md: at most 25 MB a file (**413** `too_large`), 50 a task (**422** `attachments`), 1 GB a person (**507** `quota`), no programs or scripts (**422** `name`), not empty (**422** `body`); the name is made safe (no folder, no `<>:"|?*`, at most 255). Only the person who added an attachment removes it (**403** `forbidden`; as comments); every member of a team project sees and downloads it. The bytes are kept in the database (`TaskAttachmentContent`), a removed attachment loses them at once |
| `GET teams` | `[ { id, name, description, color, role: "owner" \| "member", members, projects } ]`, the teams of the person (the page `/Teams`) |
| `POST teams` `{ name, description?, color? }` · `PATCH teams/{id}` · `DELETE teams/{id}` | 201 / 200 the team · 204. The person who makes it is its owner; only an owner changes or deletes it (403 for a member, 404 for others). A new name raises the team's projects (their `teamName`). Deleting it makes its projects personal projects of the person who deletes it |
| `GET teams/{id}/members` | `[ { id, userId, name, email, role, isMe } ]` – `id` is the membership, `userId` the person (assignee, rotation) |
| `POST teams/{id}/members` `{ email }` · `PATCH teams/{id}/members/{id}` `{ role: "owner" \| "member" }` · `DELETE teams/{id}/members/{id}` | 201 / 200 the members · 204. An owner adds people by the address of their account (422 `email`: one message for "no account" and "already a member"), changes roles (a team keeps one owner: 422 `role`) and removes members; every member can remove themself (leave; the last owner cannot: 409 `last_owner`). Tasks of a person who goes lose them as assignee and in rotations |
| `GET teams/{id}/plan?from=yyyy-MM-dd` | the cleaning plan ("Putzplan", the page `/Teams/Putzplan`) of the week of `from` (default this week): `{ teamId, teamName, weekStart, weekEnd, anyPlan, members, entries: [ { taskId, content, projectId, projectName, date, assigneeId, assigneeName, isNext, done, doneBy } ] }` – the repeating team tasks with a rotation, rolled forward into the week, whose turn it is, and what was done (by whom) |
| `GET events` | Server-Sent Events: `event: changed` whenever something the person sees changed elsewhere, `: ping` every 25 s, `retry: 5000` |

Ids are MatDo's numbers as strings (`"47"`); a body may send them as strings or numbers. Field names are read without regard to case, unknown fields are
ignored (`formatVersion`, a newer client's fields).

**Task fields** (`POST tasks`, `PATCH tasks/{id}`): `content`, `description`, `priority` (1–4), `dueDate` (`yyyy-MM-dd`), `dueTime` (`HH:mm`), `durationMinutes`
(1–1440, else 422; it stands without a date too), `plannedAt` (`yyyy-MM-ddTHH:mm`: the time a repeating task was moved to for just this occurrence – it counts while its
day is `dueDate`, `dueTime` stays the usual one; every other change of date, time or rule ends it), `recurrence`
(MatDo's rule, normalised; anything else 422), `recurrenceText`, `deadlineDate`, `projectId`, `sectionId`, `parentId`, `assigneeId` (a member of the project's
team), `sortOrder`, `labels` (label ids), `labelNames`, `rotation` (`PATCH` only: user ids of members of the team of the project, in order – a repeating task hands over to the next of them at each check-off; `[]`/`null` ends it; the assignee becomes the first when not one of them; 422 for a personal project). A `PATCH` changes only the fields in the body; `null` clears (`priority` null = 4, `content` null or empty
is 422). `dueDate` null also clears the time and the repetition; a repetition without a date starts today, a new one starts on its first fitting day on or
after the date (as the date panel of the page). `projectId` moves the task with its sub-tasks (any depth): the section goes, the parent goes, an assignee who
is not in the new team goes. `parentId` makes it a sub-task: it takes the parent's project and section (a parent below itself is 422). `labels` is the full list
of the person's labels on the task (labels other members put on a shared task stay); `labelNames` alone is the full list by name, with `labels` it adds to
it; unknown names are made only when the person lets MatDo make labels (`User.AutoCreateLabels`). The source of a task made here is `Mobile` for the client
`matdo-ios` (the iPhone app MatDo; also its old name `thixdo-ios`), `App` for every other.

Every change goes the way of MatDo's pages – the same services, the soft delete, the audit columns, `LiveService.TasksChangedAsync` for the open windows – so an
open MatDo window shows it at once, and `TaskService.StampAsync` changes with it.

## The change feed

`GET changes` without `since` or with a cursor it cannot use answers everything: `{ full: true, projects, labels, tasks, settings, deleted: [], cursor }` – the
projects the person sees (archived ones too, with their sections), their own labels, every open task and the tasks completed in the last 30 days. With
a cursor it answers what changed after it (`full: false`): the projects, labels and tasks whose `UpdateDate` is newer, and `deleted`
(`[ { kind: "task" | "project" | "label", id } ]`, soft deleted after the cursor). `settings` (the keywords, `{ id: "settings", revision, updatedAt, keywords:
{ project, label, priority, description, deadline, section } }`) comes every time.

The cursor is `<ticks>.<hash>`: the moment it read minus 5 s (a save that was running then is read again; a record may come twice, the client keeps the newer
`revision`) and the first 12 hex digits of the SHA-256 of the ids of the projects the person saw then. It is opaque for the client. It cannot be used – and the
answer is full – when it is not one, when it is older than **25 days** (the housekeeping removes what was deleted 30 days ago: the `deleted` list would miss
it), or when the person sees other projects than then: MatDo compares the projects seen now that are older than the cursor, with those deleted since, against
the hash – so a project made or deleted is an ordinary change (`projects` / `deleted`), while a project shared with the person (its tasks are older than the
cursor) or taken away from them (no deletion says so) makes the answer full and the client replaces its state.

`revision` = the ticks of `UpdateDate`, `updatedAt` = `UpdateDate` (UTC, with offset), `updatedBy` = the display name of the person who saved it last.
**What raises a record's `UpdateDate`**: `AppDbContext.SaveChanges` raises the `UpdateDate` of the task of every label, comment, check-off or rotation row that
is added, changed or deleted, and of the project of every section; deleting a label (`TaskService.DeleteLabelAsync`) or a section
(`ProjectService.DeleteSectionAsync`) raises the tasks that had it; a project that changes its team raises the tasks whose assignee goes.

A **task** carries the format's fields; `labels` names only the person's own labels; `comments` (`{ id, author, text, createdAt, authorId }`, oldest first; only one's own can be deleted), `attachments` (`{ id, name, size, contentType, createdAt, createdBy, createdById }`, oldest first; `[]` without), `rotation` (user ids, in order; `[]` without) and
`completions` (`{ id, at, by, dueDate, nextDue }`, newest first, at most 100); `recurrenceText` is the words it was read from or MatDo's name of the rule. A
**project** carries `sections` (`{ id, name, sortOrder }`), `teamId`/`teamName`; the inbox is named in the person's language ("Eingang"/"Inbox"); `view` is how the project is shown (`list`, `board`, `calendar`; ThixDo `docs/FORMAT.md` › Project), the same on the pages (`Project.View`, migration `ProjectView`), so a project switched to Kanban on the iPhone opens as Kanban in the browser.

Limits: a task another member moves out of a shared project into a project the person cannot see stays in the client until its next full answer (it is no
deletion); a team renamed shows its new `teamName` with the next change of the project.

## Live

`GET events` opens a stream in `LiveService` with the tab `app:<device id>`. `AppDbContext` tells the streams of the apps after every save that touched a task,
project, section, label, comment or check-off (whoever made it: a page, the webhook, another app), the people who see it get `event: changed`
(`data: {"kind":"changed"}`); the device that made the change is not told. The windows of the pages keep their own events (`tasks`), the apps get none of them.

## Where things are

| Part | Code |
|---|---|
| Endpoints (thin) | `Api/AppsApi.cs` (also the rate limits and their JSON answer) |
| Sign-in, tokens, the bearer scheme | `Services/Apps/AppDeviceService.cs` (`AppDeviceService`, `AppTokenHandler`); pages `Pages/Account/Apps/Index` (Verbundene Apps) and `Pages/Account/Apps/Link` |
| Reading (me, the feed, records) | `Services/Apps/AppSyncService.cs`, the shapes `Services/Apps/AppRecords.cs` |
| Changes | `Services/Apps/AppEditService.cs` (over `QuickAddService`, `TaskService`, `ProjectService`), the body `Services/Apps/ApiBody.cs` |
| Teams, members, the plan | `Services/Apps/AppTeamService.cs` (over `TeamService`, `TaskService.PutzplanAsync`) |
| Raising `UpdateDate`, telling the apps | `Data/AppDbContext.cs` (`Stamp`/`Touch`), `Services/LiveService.cs` (`AppsChangedAsync`) |
| Tables | `AppDevice`, `AppDeviceCode`, `Task.ClientId` (unique per creator); migration `AppApi` |
| GDPR | `AccountDataService`: the export lists `connectedApps` and `appSignIns` (no hash), the erasure deletes them with the account |
| Attachments | `Services/AttachmentService.cs` (limits of `MatDo.Domain.Records.AttachmentRules`), `Services/Apps/AppEditService.Attachments.cs`; tables `TaskAttachment`, `TaskAttachmentContent` (migration `Attachments`); the task page `Pages/Tasks/Edit` + `js/attachments.js` |
| Tests | `tests/MatDo.Tests/Platform/AppSignInTests.cs`, `AppApiTests.cs`, `AppTeamsTests.cs`, `AttachmentTests.cs` (+ `AppKit.cs`) |
| A token for tests | `node scripts/test-token.mjs <MatDo>` (signs in `admin@example.com` / `Start12345`, allows a device in the web, prints the token) |
