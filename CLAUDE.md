# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code.

## What MatDo is

A SaaS task manager with the features of Todoist plus teams. The heart is the **quick add**: one line of German or English text is read into a task (date, time,
repeating, `#project`, `/section`, `@label`, `p1..p4`, `{deadline}` and the **keywords** each person defines, e.g. "Projekt EIMER"). The same parser serves the
editor (live, marks in the text) and the **webhook** (`POST /api/v1/webhook/{token}`, for Apple Shortcuts dictation). Teams share projects; tasks of team projects can be assigned.
UI languages: **English and German** (catalog, see below). Port **6006**. Accent **#d03d33** (Todoist-like red, AA with white).

Stack: .NET 10, ASP.NET Core **Razor Pages**, EF Core + **PostgreSQL**, the **MatUi** toolkit of the sister project MatDesign (copied into `wwwroot/matui`, never edited by hand;
copied from MatDesign itself: `http://localhost:8060/ui/matui.css`, `matui.js`, `matui.boot.js`, `matui-icons.svg` of the running MatDesign, the bundle of `../MatDesign/src/MatUi` – never from a sister app, their copies are older; version and build in the first line of `matui.css`). Follow the rules of MatDesign (`../MatDesign/src/MatDesign.Core/RuleBook.cs`), e.g. LIST-11: an empty list offers its first item in `mat-empty--first` (partial `_DoEmpty`).

## Product and shell (MatDesign docs/PRODUCT-MODULES.md)

MatDo is two things in one repository: **the product** `src/MatDo.Web` (a Razor class library: its data `MatDoDb` in the schema `matdo` with its own
migrations, the business layer, the pages, the browser API, the app API, the webhook, push and live, its texts and scripts) and **the standalone shell**
`src/MatDo` (the deployable: `Program`, accounts, sessions, sign-in, register, password, the account's data, the device sign-in of the API for apps, the
administration, MatPlatform, the layout with MatDo's brand, the PWA at `/`). MatCloud hosts the same product through the adapter `src/MatDo.CloudModule`
(as packages `MatDo.Web` + `MatDo.CloudModule`); a feature of MatDo lands in `MatDo.Web` and reaches both. Rules (tests in `tests/MatDo.Tests/Product/ArchitectureTests.cs`):
- **MatDo.Web knows no host**: no reference to MatCloud (not even its contract), the shell or MatPlatform. It asks the seam `Hosting/IDoHost` (who acts as a
  `DoActor`, the people of ids, the one person a team adds, the base path, the layout, the public address, the connection, the clock), implemented once per
  host (`src/MatDo/Platform/StandaloneDoHost.cs`; tests: `tests/MatDo.Tests/Product/FakeDoHost.cs`). Pages and endpoints read the person through
  `CurrentPerson` (made from the `DoActor`); below the pages nothing touches `HttpContext`.
- **A person** is `matdo."Person"` with the host's account id (name, address, zone, language, the automatic projects and labels, reminders, digest); every
  table of MatDo points to it. The shell's `User` keeps e-mail, password hash, role, lockout, look and the MatIdentity subject; `AccountService` makes the
  person with the account (`PeopleService.EnsureAsync`), the session joins both into the `UserSnapshot`.
- **Links only through `asp-page` / `Url.Page`**, never written addresses (MatCloud prefixes MatDo's pages with `/Do`); scripts build addresses with
  `MatDoHost.page()` / `MatDoHost.api()` (js/shell.js, from `#md-shell` of the partial `_MatDoShell`). MatDo's pages name its own layout `_MatDoLayout` (`@{ Layout = "_MatDoLayout"; }` in every page: MatDo.Web has no `_ViewStart`, a host's at the same path would hide it) inside the host's (`IDoHost.Layout`): it draws `_MatDoShell` (MatDo's icons, the task menu, the quick add dialog, texts, scripts) in the section Scripts after the host's MatUi script; the standalone layout draws it itself only on the shell's own pages and links `_MatDoHead` (MatCloud: `ICloudModule.Stylesheets`). The menu is MatDo.Web's `_MatDoNav`, MatDo's settings entries `_MatDoSettingsNav`.
- **Texts**: MatDo.Web's own files hold every key it uses (`TextCatalogTests`); the shell adds its own (`TextCatalog.AddSource`).
- **The shell has no line for MatCloud**; what only MatCloud needs is in the adapter.
- The standalone MatDo takes MatDo.Web as a project (the product of the same commit), MatCloud as a package.
- **The adapter** `src/MatDo.CloudModule` (`DoModule : ICloudModule`) compiles against MatCloud's contract `MatCloud.Modules` only (`$(MatCloudModulesVersion)`,
  PrivateAssets="all", GitHub Packages through `nuget.config`: set `NUGET_AUTH_TOKEN` to a token with read:packages) and the product: `CloudDoHost` (MatCloud's
  Actor → DoActor, accounts → people, `FindToShareWithAsync` → the team's lookup), pages under `/Do` (`PrefixPages`), app API `/api/v1/do`, browser API
  `/live/do`, webhook `/api/v1/do/webhook`, `DoPersonFilter` (person and the move of the old `/Do` items at the first visit, `DoImport` → `ListImportService`),
  `DoRedirects` (old `/Do/...` addresses through `matdo."LegacyId"`). Tests: `tests/MatDo.CloudModule.Tests` (the host's services as fakes of the contract).
  Workflow `module.yml` publishes `MatDo.Web` + `MatDo.CloudModule` with one version (`MatDoModuleVersion`) and tags `MatDo.Module/v<version>`; a change of the
  module needs a new version.

## Build / run / test

- `dotnet build MatDo.slnx` (note `.slnx`), `dotnet test` (xunit: `tests/MatDo.Domain.Tests` = parser, recurrence, records and the shared fixtures; `tests/MatDo.Tests` = catalog, services ...; `tests/MatDo.Tests/Platform` starts the app with `WebApplicationFactory` and needs PostgreSQL in `MATDO_TEST_DB` (an admin connection string, a database per test class), skipped without it; CI has a postgres service).
- **Run / test the app: rebuild the container** – `./scripts/redeploy.ps1` (`-Clean` removes the volumes). Stack `docker-compose.local.yml`: web 6006, pgAdmin 6007, Postgres 6008.
  The local network has a fixed subnet (10.253.66.0/24): this PC runs out of Docker address pools.
- Compose files: `docker-compose.yml` (main, `:latest`), `docker-compose.dev.yml` (dev, `:nightly`, pgAdmin), `docker-compose.local.yml` (build). **No `${}` placeholders, no environment
  for the web service** (defaults are in `appsettings.json` / the Dockerfile), stack name sets the prefix, so services are `web`/`db`/`pgadmin` and volumes `web-data`/`db-data`/`pgadmin-data`.
- E2E: `tests/e2e` (`npm install`, then `node run.mjs http://localhost:6006`): Playwright with its own headless shell – never an installed Edge or Chrome on
  Windows (each start costs a failed Windows sign-in). Screenshots in `docs/images/`. Check 390 px and dark mode for every new page.
- Migrations: MatDo's data `dotnet ef migrations add <Name> -p src/MatDo.Web -s src/MatDo.Web -o Data/Migrations --context MatDoDb` (schema `matdo`, history
  `matdo.__EFMigrationsHistory`, run by both hosts); the shell's accounts `dotnet ef migrations add <Name> -p src/MatDo -s src/MatDo -o Data/Migrations --context AppDbContext`
  (schema public, always through `ShellDatabase.UseAccounts`: the compose user is named `matdo` like the schema, so without its search path PostgreSQL would look there first). At start-up the shell's run first (its `MoveToMatdo` moved the old tables into `matdo` once and marked MatDo.Web's `Initial` as done), then
  MatDo.Web's (`MigrateMatDoAsync`). `Product/MigrationTests` compares the moved schema with MatDo.Web's own and moves a database of real shape there and back.
- Git Bash `curl -d` with umlauts sends Latin-1: test the webhook with `--data-binary @file` (UTF-8).

## Map

```
src/MatDo.Domain                THE domain, a package for the whole family (MatDesign docs/DOMAIN-PACKAGES.md): MatDo takes it as a project, MatDo Desktop and
                                MatCloud's module "do" as the NuGet package MatDo.Domain (GitHub Packages, workflow domain.yml: a new <Version> in the csproj is
                                published and tagged MatDo.Domain/v<version>; a change without one fails). Pure, trimmable (IsAotCompatible), no reflection.
  Parsing/QuickAddParser.cs     THE parser (pure): candidates per kind, accepted left to right (longer first, one per kind, labels many); the rest is the title
                                Days in short (`ShortDays`: "mo", "Di.", "mor"; 1.5) are looked at only when no other day is in the text (`IsShortDay`); "so", "do", "sat", "sun", "tue" only where
                                the text around them says a day; "Mo-Fr" and "Fr. Müller" are none. A weekday right before a date belongs to it ("Do, 24.12.")
                                Repeats with an ordinal (1.6): "every 2nd monday" is the second of the month, "jeden 2. Montag" every other week (as "jeden zweiten"); a day of
                                the year ("jeden 27. Januar") is y:1 whose first date is that day (`YearDay`); "every 5th friday" has no rule and is no repeat
                                Before a unit or a number any ending of "jede" is read (1.6.1: "jede 3 Monate", "jedes Monat"), and "vierteljährlich" is "jedes Quartal"
  Parsing/Recurrence.cs         rules d:n, wd, w:n[:dows 1,4], m:n[:day|L|1x1|Lx5], y:n, options ;c (from the check-off) ;u=date (end); NextDue() for checking off
                                (null after the end: completed), FirstOnOrAfter() for a start date; the parser also reads "bis 31.12.", "ab Erledigung", "every!"
  Parsing/KeywordKind.cs        the kinds of keywords (stored numbers)
  Calendar/ProjectCalendar.cs   the calendar of a project (pure, since 1.1): a month (its weeks from Monday) or a week, paging, the later dates of a repeating
                                task (Occurrences); Days<T> with a row's fields (CalendarTask; MatDo: Services/TaskCalendar.cs, records: CalendarTask.Of);
                                Fixtures/calendar.json (MatDo for iOS passes it too)
  Calendar/DayPlan.cs           the timeline of a day (pure, since 1.4): Layout (the scale – an hour with tasks higher than a free one –, columns of what overlaps, free time),
                                PlaceOf (at a time, without one, not on the day), TopOf/MinuteAt in steps of 15; Fixtures/dayplan.json; the web, the desktop and iOS draw it
  Texts/Dates.cs, Text.cs       dates in words, the texts of the domain (EN/DE, the same as the catalog: DomainTextTests); Languages.Resolver = the request's
                                language (Localization/Languages.cs, a module initializer); MatDo uses Dates through a global alias (MatDo.csproj)
  Records/                      the records of the format (ThixDo docs/FORMAT.md: a folder list, MatCloud's general sync), RecordFormat (source-generated JSON),
                                TaskRules (check-off and reopen as TaskService.CompleteAsync/ReopenAsync, merge per field; Fixtures/taskrules.json) – MatDo's
                                own API keeps its bodies (Services/Apps/AppRecords.cs); a change of the check-off rules in TaskService goes into TaskRules too
  Fixtures/*.json               the shared cases (quickadd, recurrence, calendar, dayplan, taskrules): MatDo.Domain.Tests checks them (MATDO_WRITE_FIXTURES=1 writes them anew), MatDo for iOS
                                passes them too (Swift package MatDoFixtures of Package.swift, taken by the commit of a tag MatDo.Domain/v*)
src/MatDo.Web                   THE product (Razor class library; namespaces MatDo.*): Hosting/ (IDoHost, DoActor, DoAddresses, MatDoWeb = AddMatDoWeb/
                                MapMatDoWeb/AddMatDoRateLimits/MigrateMatDoAsync, DoAssets), Data/ (Entities incl. Person and DoSetting, MatDoDb, Migrations), Services/,
                                Services/People/ (CurrentPerson, PeopleService, PersonDataService = MatDo's part of the GDPR export and erasure), Api/ (AppApi =
                                /api/app, PushApi, WebhookApi, AppsApi = the calls of /api/apps/v1 behind the host's guard), Pages/ (the product's pages and partials,
                                _MatDoHead/_MatDoShell for the host's layout, _ViewStart takes IDoHost.Layout), Controls/, Localization/, Resources/Texts, wwwroot/
                                (served as _content/MatDo.Web/...: css/app.css, js/*.js incl. shell.js)
src/MatDo                       the standalone shell (the files below that are not in MatDo.Web)
  Program.cs                    composition root (cookie auth with DB sessions, MatIdentity sign-in, the bearer scheme of the apps, platform contract, razor conventions, rate limits "webhook"/"signin"/"appsignin"/"apps", /health, APIs)
  Infrastructure.cs             HealthCheck (--healthcheck on /api/health), Database.MigrateWithRetry, SecurityHeaders (CSP: no inline script/style), MaintenanceService, EmptyStringBinderProvider
  Data/Entities.cs, AppDbContext.cs   PascalCase singular tables, Id BIGINT, audit columns, UpdateState soft delete (SaveChanges), Token (uuid) on UserSession and WebhookToken
  Services/AppMenus.cs          the menus of MatDo in a shell's bar (MatOS shows them in its status bar while MatDo's window is in front, like the menu bar of a Mac): MatDo,
                                File (new-task clicks the quick-add button of the top bar, data-app-command), Go; _Layout writes them into <template data-app-menu>, matui.js
                                gives them to the shell (MatUi 0.13.0 with MatUi.appMenu, MatDesign PR #7), MatPlatform's MatAppMenuTagHelper adds data-app-shell from MAT_FRAME_ANCESTORS
  Services/QuickAddService.cs   ParseContext of a person (projects, labels, sections, keywords) + CreateAsync (editor and webhook); manual choices win over the text, Default* lose
  Services/ProjectService.cs    visibility: personal (owner) or team (members) – every task query starts with Visible()
  Services/TaskService.cs       rows of lists (TaskRow), complete/reopen/delete/reorder, MoveToSectionAsync (a card of the board), MoveToProjectAsync (the menu, the API), labels
  Services/DayTimeline.cs       the timeline of Heute for the page (DayPlan with MatDo's rows; struts instead of inline styles)
  Services/TaskCalendar.cs      the calendar of a project for MatDo's rows (ProjectCalendar of MatDo.Domain; CalendarDay/CalendarItem are global aliases in MatDo.csproj)
  Localization/                 TextCatalog + CatalogLocalizer (L, Text.T), Languages (en/de, provider, cookie), ClientTexts (html attributes, Js.* block)
  Resources/Texts/*.json        the texts, EN and DE
  Services/TeamService.cs, MenuService.cs (menus of the switcher), Ui.cs, TaskTools.cs (toolbar of task lists), QuickAddEditor.cs (editors of a page)
  Api/WebhookApi.cs             POST /api/v1/webhook/{token} (+ Bearer variant): JSON / form / text → task, 201 JSON with message
  Api/AppApi.cs                 /api/app/parse (live parse), repeat (presets, days of a month, a rule read back), tasks/{id}/complete|reopen|due|plan|duration|priority|delete|move|project, tasks/reorder (cookie + RequestVerificationToken header)
  Api/AppsApi.cs                THE API for apps /api/apps/v1 (ThixDo desktop + iOS; contract ThixDo docs/MATDO-API.md, notes docs/APP-API.md): device/start|poll,
                                me, changes, tasks (+quick, complete, reopen, reorder, comments, rotation), projects (+sections, members, teamId), labels, teams (+members, plan), parse, events; thin, its rate
                                limits "appsignin"/"apps" and their JSON 429
  Services/Apps/                AppDeviceService (device sign-in RFC 8628 in short, tokens mdo_ as SHA-256, Verbundene Apps, AppTokenHandler = the bearer scheme
                                "MatDoApp", only /api/apps/v1), AppSyncService (me, the change feed with its cursor, records in ThixDo's format: AppRecords),
                                AppEditService (every change of the API over QuickAddService/TaskService/ProjectService), AppTeamService (teams, members, the Putzplan over TeamService), ApiBody (the JSON body: missing = untouched,
                                null = cleared, ids as strings or numbers)
  MatPlatform/                  the platform package of MatDesign, 2.5.0 (a copy: node tools/matplatform-copy.js src/MatDo in MatDesign; never edited here): contract 2, the Connections area
                                (<mat-connections />, /api/connections, kept in /data/matplatform), MAT_PUBLIC_URL, MAT_FRAME_ANCESTORS
  Platform/MatDoPlatform.cs     the platform contract 2: GET /api (tiles, the two settings, actions, roles; consumes identity.oidc; contributes the launcher MatDo with the
                                quick actions Add task/Today/Upcoming/Inbox and the admin widgets tasks/users), state, configure (publicUrl fixed while MAT_PUBLIC_URL is set),
                                cleanUp, health – values from InstanceService
  Platform/MatDoIdentityUsers.cs  sign-in through MatIdentity (ExternalSignInService: by sub, link only after the password, role claim) and the back-channel logout
  Services/InstanceService.cs   numbers, system settings (the public address in force: MAT_PUBLIC_URL, else the stored one: PublicUrlOf; the look: LookAsync/SaveLookAsync), database check, housekeeping
                                (platform, /Admin/System, MaintenanceService)
  Controls/                     ONE code base per control: <md-field>, <md-buttons>, <md-table>, <md-tabs>; partials _DoToolbar, _DoPager, _DoFormSummary, _TaskList, _QuickAdd (MatDo.Web's shared partials never take a name a host may use: MatCloud has _Toolbar, _Pager, _Empty, _FormSummary of its own, and a host's partial would win)
  Pages/                        Today, Upcoming, Inbox (→ project), Projects/, Sections/, Tasks/ (Add = target of every editor, Edit, Index = filter, Completed), Labels/, Teams/,
                                Account/ (profile, Keywords/, Webhooks/, Apps/ = Verbundene Apps + Apps/Link = the code of a device, Password, Login, Register, Logout), Admin/ (Users/, Connections = <mat-connections />, System)
  wwwroot/js/quickadd.js        the editor: mirror with <mark>s behind a transparent textarea, chips, pops, Enter/Esc, Q opens the dialog
  wwwroot/js/tasks.js           checks in the background, mat:reorder → order
  wwwroot/js/views.js           the board and the calendar of a project: the keyboard of the board, a day opens the quick add (MatDoQuick.open in quickadd.js); MatDoBoard/MatDoCalendar for drag.js
  wwwroot/js/day.js             the timeline of Heute: times under the pointer, the lower edge, the keys of the handles, free time, the line of the time it is
  wwwroot/js/drag.js            a task in the hand: every drag of a task with a pointer (rows, cards, the calendar), its card, the line, the targets of the menu, the groups and the columns
  wwwroot/css/app.css           accent + md- classes only, tokens of the toolkit
  wwwroot/robots.txt, llms.txt, manifest.webmanifest, favicon.svg, img/logo/ (logo in detail levels)
```

## Conventions

- **Languages (EN / DE) – every text**: `Resources/Texts/*.json`, one key `Area.Thing` → `{"en", "de"}` (MatBill pattern). Views: `@L["Key"]` (injected in `_ViewImports`), code: `Text.T("Key", args)` (`MatDo.Localization`), scripts: keys `Js.*` come as a JSON block (`ClientTexts.Script()`, read with `t(...)`). Language: account (`User.Language`, empty = browser) → cookie `.MatDo.Language` (switch on the pages without a menu, POST `/language`) → Accept-Language → en. `Dates` writes names in the current language. The webhook answers in the language of the token owner. `TextCatalogTests` fails for a missing key, a missing language or different placeholders. No literal UI text in code.
- **Only toolkit controls** (FORM-12, FORM-15): fields go through `<md-field>`; a date is `kind="date"`, a time `kind="time"` (MatUi pickers, posting 2026-10-10 / 09:30), a choice from a list `kind="select"`/`"picker"` (MatUi select picker), up to five exclusive choices `kind="radios"`. No native `type=date|time` and no native `<select>` anywhere (also not in partials like `_QuickAdd`/`_DoToolbar`: write the `mat-picker` markup; set a picker from code with `MatUi.picker.set`, after `form.reset()` call `MatUi.picker.init(scope)`). Check new fields against the RuleBook before building them.
- **The quick add dialog takes the context of the page**: a page calls `QuickAddDefaults(new QuickAddContext(...))` (Today/Upcoming: due today, a project: the project, a label: the label, a task: its project and section); `_Layout` builds the dialog with it. Defaults, not choices: what the text says wins; the date button shows the default day; an archived project is no default (the inbox, also in `QuickAddService`). After a task an editor of a list is open again (`?qa=<editor>`), the dialog stays open for the next one (emptied, same project and day; the page is drawn anew when it closes). The calendar's day number is a link to `?day=<date>&qa=qa-day` (the day chosen, its editor open: adding without the script, several on one day); with the script it opens the dialog with that day.
- **The task controls are one code base**: the date (day, time, repeat, date in words) is the panel `_DuePop` + `MatDoPick.due` (pick.js; its repeat view: presets for the date and a rule of one's own – every n days/weeks/months/years, weekdays, day of the month, from the check-off, end date – named by `/api/app/repeat`; a rule picked by hand wins over the text), the priority `_PriorityPop` + `MatDoPick.priority`; the quick add, the page of a task (date, deadline, priority as fields that open the panel, `taskedit.js`) and any new place use them – never separate date/time/repeat fields. An open panel stays open when only the height of the window changes (the keyboard of a phone, the bar of its browser); another width closes it, and on a touch screen no field of it takes the focus (E2E: `tests/e2e/datepanel.mjs`). Filters with up to four values are `mat-options` in the filter dialog, more are a select picker; a view option such as "show completed" is a filter there, not a button of its own.
- **Few words**: no key hints (`<kbd>`) on the pages and no subtitle or field hint that only repeats the label; every key of the app is listed on `/Account/Hotkeys` (settings menu) – a new key goes there. A subtitle carries information (a date, a count), not an explanation.
- **Phone app first**: task views put search / filter / sort as icon buttons into the top bar (`ToolbarModel.InTopBar`, partial `_ToolbarTop` in `@section TopActions`, at most four with the + of the quick add); the chips stay above the list. Rows: swipe right = complete, left = tomorrow / delete (MatUi `mat-item--sliding`, `mat:item-action`), long press / right click / menu key = `_TaskMenu` (popover, a sheet on phones; APIs `/api/app/tasks/{id}/due|priority|delete`). Buttons that are not the main one carry `md-btn-collapse` (icon only below 600 px, label as aria-label/tooltip). Popovers (`popover="manual"`) for panels and menus so a dialog never clips them; reset the UA `width: fit-content` on phones.
- **PWA / offline (small on purpose)**: `wwwroot/sw.js` keeps only the static files and `offline.html`; pages always come from the network, without one the offline page. There new tasks are noted (and in the quick add while offline): `js/offline.js` keeps them on the device (localStorage `md-notes`, per account) and sends them when the network is back to `POST /api/app/capture`, which goes the way of the webhook (`WebhookApi.FromTextAsync`: keywords, dates, #project; source `Offline`). Nothing else is queued: checking off, dates, delete need the network and say so. `pwa.js` (registration, `?quick=1`, share target). Inputs have 16 px on touch screens and `touch-action: manipulation` (no iOS zoom). Bump `VERSION` in sw.js when the shell files change.
- **Notifications (Web Push)**: `Services/Notifications/PushService` (VAPID pair made at the first need and kept in `SystemSetting`; sends only to the push services of the browsers – `IsPushService`, no other address, SSRF; a 404/410 deletes the `PushDevice`), `NotificationService` (every minute: the reminder of a task with a time, `User.ReminderMinutes` before, once per due moment `Task.RemindedFor`; the daily overview at `User.DigestTime`). Page `/Account/Notifications` + `js/push.js` (subscribe/unsubscribe/test via `/api/app/push/*`), `sw.js` shows them, sets the number on the app icon and does the actions Done/Tomorrow (through the queue without a network). Headless/Playwright browsers cannot subscribe: test the server with a stand-in push service that decrypts (http_ece).
- **Live**: `LiveService` (singleton, in memory: one instance) keeps the open windows of each person (`GET /api/app/events`, Server-Sent Events, a ping every 25 s); the webhook and every change of the app API (filter `LiveAsync`) tell the people who see the project, except the window that made it (header `X-MatDo-Tab`, sent by offline.js/tasks.js). `js/live.js` reloads the page when nothing is in the way (no typing, dialog, panel, drag) and marks the new task; the stream is closed while the window is hidden. A new place that changes tasks calls `LiveService.TasksChangedAsync`.
  A window back from the background (hidden > 5 s) compares the fingerprint of its lists (`GET /api/app/stamp`, `TaskService.StampAsync`: counts and newest changes of the tasks, projects, sections, labels, check-offs and comments the person sees, and the day) with the one it kept at its start and reloads only when it differs; tasks.js fires `md:changed` after its own changes so live.js takes the new one. A new kind of data shown in a list goes into `StampAsync`.
- **No flicker (the first frame is the finished page)**: matui.js builds its controls at DOMContentLoaded, and the browser may paint before. Whatever the toolkit adds or moves must already be right in CSS: MatUi (0.15.0 and later) hides the swipe options of a list that is not `is-ready` yet, keeps the room of the More button and holds the place of a picker with an empty field until its button comes (`@media (scripting: enabled)`); app.css only takes that room away on a touch screen, where MatDo hides the More button; every open task row has its `md-task__aside` from the server; the palette colours (`ProjectService.Colors`) are set by attribute in app.css, and the server writes the status bar colour of the look (`AppLook.ThemeColorMetas`, values measured from MatUi; update them with a new MatUi). Check a change to a list with the first frame against the finished page (matui.js blocked vs. loaded: no pixel may differ, at 1280 and 390 px, light and dark).
- **Between pages**: cross-document view transitions (app.css, `@view-transition`, not with reduced motion): `.mat-nav`, `.mat-topbar` and `.mat-main` have names (md-nav, md-topbar, md-main) – the menu and the bar stay, the content fades through. Never give another element one of these names, and keep the root without a cross-fade (it lets the white of the window through). A row that goes animates out and closes its gap (`leave` in tasks.js, Web Animations, is-leaving).
- **Check-offs and history**: `TaskService.CompleteAsync` / `ReopenAsync` are the only ways to check a task off or take it back (lists, menu, swipe, task page,
  Putzplan, notification actions all go through them). Every check-off writes a `TaskCompletion` (who, when, for which date, whose turn; for a repeating task
  `NextDue`). A repeating task stays one task: it moves on, hands over to the next person of its rotation (`TaskRotation`, the "Putzplan"), and opens its
  sub-tasks again; its deadline moves with the date; past its end date the check-off completes it. Reopen takes back the newest check-off (a repeating task back to that date and person while nobody moved it since, `CanUndo`).
  `/Tasks/Completed` lists the check-offs (one row per time, under a heading per day in the person's zone while sorted by time), the task page shows its history (with `→ NextDue` of a repeating check-off) and reopens a completed task (Reopen, also one completed without a check-off), `/Teams/Putzplan?id=` shows a team's week person by person.
- **Views of a project** (`Project.View`, field `view` of the API for apps and of ThixDo's format: `list` | `board` | `calendar`, the project's, as in Todoist –
  every device and member sees the same; everyone who sees the project may switch it, page handler `View` and `PATCH projects/{id}` alone; an unknown name of a
  newer client is kept and shown as the list). `Pages/Projects/View` draws the list, `_Board` or `_TaskCalendar` (shared), all from the server (the first frame is the finished
  page). MatUi has no board and its schedule (LIST-14) cannot drag, so both are made of MatUi lists, buttons, `mat-seg` and tokens after LIST-14/LIST-15 (a MatUi
  control for them belongs to MatDesign). **Board**: a column per section plus "Ohne Abschnitt" (`_TaskList` with `Board`: cards, no swipes, the handle, the
  priority written); a card is a task of its own (its sub-tasks counted); `POST /api/app/tasks/{id}/move { sectionId, ids }` (sub-tasks along, a sub-task becomes
  a task); new column = `AddSection`. **Calendar**: `ProjectCalendar` (month/week, kept in the cookie `md-cal`, the period in `date`, the chosen day of a phone in
  `day`), repeating tasks rolled forward as dimmed occurrences that are not dragged (only the task moves, `/api/app/tasks/{id}/due` keeps time and rule = this
  date only, as iOS `Schedule.resolve`), the tasks without a date in a strip (a drop there clears the date). `data-*` attributes are always written by Razor, even
  null: write the optional ones with `Html.Raw` (views.js and live.js look for `[data-drag-task]`, `[data-md-dragging]`).
- **Views of all tasks** (`Pages/Tasks/Index`, "Filters & search"): the same switch list | board | calendar, here the browser's (cookie `md-tasks`; a project keeps its own).
  Board = `_ProjectBoard`: a column per project with a task (the inbox always, not with a filter), `TaskListModel.BoardProject` → `data-board-project`: a card dropped there goes
  through `/tasks/{id}/project`, its place is the sorting's. The calendar is the one of a project: `CalendarModel.BuildAsync` (Controls) and the shared `_TaskCalendar`. The head of a
  page is one row (`.mat-page__actions`) that goes under the title when it does not fit beside it. E2E at three widths: `tests/e2e/taskviews.mjs`.
- **How long a task takes and the timeline of Heute** (`Pages/Today`, switch List | Timeline in the cookie `md-today`; `_Timeline`, `DayTimeline`, day.js, `DayPlan` of
  the domain): `Task.DurationMinutes` (1–1440, stands without a date too; the parser reads "30 min", "2h", "9–10:30") and `Task.PlannedAt` (the time of just this occurrence of a
  repeating task, valid only while its day is the `DueDate`). **Where a task stands is `TaskRules.TimeOf`** (`TaskRow.DueTime` has it already), never `Task.DueTime` alone: lists,
  order, calendar, reminders; the page of a task shows the own time with "Only this time at …". `POST tasks/{id}/plan { date, time }` = `TaskRules.Plan` (a repeating task only this
  once, a team task nobody has becomes the person's), `/duration { minutes }` the lower edge; every other change of date, time or rule ends `PlannedAt`. The API for apps names
  it `duration` in `me.features`. The page has no inline style (CSP): heights are svg struts, the scale is `data-points`; a change goes into `Fixtures/dayplan.json` first
  (the desktop and the iPhone lay out the same day). E2E: `tests/e2e/timeline.mjs`.
- **Dragging** (drag.js, as ThixDo's `TaskDrag`): every drag of a task with a pointer shows "a task in the hand" – a straight card (priority, title, its
  sub-tasks counted) below and right of the pointer names the target (→ Planung, → Morgen, → Arbeit), the place it left is faded (`is-drag-source`), a line
  (`md-drag-line`) shows the place where an order counts, the target lights up (`is-drop`), Escape puts it back. Targets: the menu's inbox and projects
  (`data-drop-project`, `POST /api/app/tasks/{id}/project` → `TaskService.MoveToProjectAsync`, sub-tasks along, a sub-task leaves its parent; its own project
  is none) and Today (`data-drop-today`, `/due`; not a task due today); in a list (`data-drag-task="list"` on every open row) a group with
  `data-drop-group`: another section (`data-group-section`, `/move`), another day (`data-group-day`: Upcoming, Today's group, `/due`), its own group = the
  order (only a list with `data-reorder`; the rows move, then `mat:reorder` as the toolkit's). The board and the calendar keep their targets (views.js).
  A mouse drags by any place of a row but its buttons (a mouse swipe gives way: drag.js sends the toolkit a `pointercancel`), a finger only by the handle
  (drag.js takes the pointer from the toolkit's reordering in the capture phase; its keyboard reordering stays). A new group a task may go to gets
  `data-drop-group` and `data-drop-name` (the hint).
- **Sub-tasks**: a project (and the inbox) shows them as a tree under their task (`TaskService.Tree`, `data-depth`/`data-parent`, fold in tasks.js); with a tool in effect the list is flat. Complete, delete and moving to another project take the sub-tasks along to any depth (`DescendantsAsync`). The page of a sub-task offers project and section: another project (`MoveToProjectAsync`) or another section makes it a task of its own there; its breadcrumbs are project › every parent › task. Comments have up to `TaskComment.MaxLength` (10,000) characters.
- **Look (MatUi `COLOR-12`)**: `data-look` on `<html>` is the installation's choice, not the user's: `SystemSetting.Look` (`airy` by default, `depth`, `standard` = the flat look), chosen on `/Admin/System`, held in memory by the singleton `AppLook` (read at the first need by `InstanceService.LookAsync`, set by `SaveLookAsync`). Both layouts (`_Layout`, `_LayoutAuth`) write it with `AppLook.Attribute`; a new layout must too. The person still chooses light or dark and the colour scheme (`/Account`).
- **API for apps** (`/api/apps/v1`, docs/APP-API.md): only the bearer token of `AppTokenHandler` (never the cookie; the token never opens a page). Errors
  `{ error, message, field? }` in the person's language: 404 for what the person may not see, 422 with the field, 409 inbox. Bodies are ThixDo's format
  (`Services/Apps/AppRecords.cs`); a new field of a task or project goes there and into `AppSyncService`/`AppEditService`. **The change feed finds records by
  `UpdateDate`**: `AppDbContext` raises the task of every TaskLabel/TaskComment/TaskCompletion/TaskRotation saved and the project of every Section; an
  `ExecuteUpdate`/`ExecuteDelete` that changes what a task or project shows must set `UpdateDate` itself (as `TaskService.DeleteLabelAsync`,
  `ProjectService.DeleteSectionAsync`) – soft delete, never a hard delete of a task, project or label (the feed lists the deleted ones). After every such save
  `AppDbContext` tells the event streams of the apps (`LiveService.AppsChangedAsync`, tabs `app:<device>`); the windows of the pages keep their `tasks` events.
  `Task.ClientId` makes `POST tasks`/`tasks/quick` idempotent per creator. Tests: `Platform/AppSignInTests`, `AppApiTests` (`AppKit`); a token for a test
  server: `node scripts/test-token.mjs <url>`.
- **Attachments** (ThixDo docs/ATTACHMENTS.md, docs/APP-API.md): `TaskAttachment` (soft, name, type by extension, size, author) and its bytes `TaskAttachmentContent` in the database (both hosts, no volume; a removal deletes the bytes at once, the housekeeping the row after 30 days); `Services/AttachmentService` checks the domain's limits (`AttachmentRules`: 25 MB a file, 50 a task, 1 GB a person, no programs) and the visibility; only the author removes one. API for apps `tasks/{id}/attachments` (bytes as the body, `?name=`), `attachments/{id}` (GET, DELETE), the field `attachments` of a task (`AppDbContext` raises the task), `me.features` + `me.limits`; the task page has the section #attachments (download through the handler `File`, delete `DeleteAttachment`, without the script the form `Attach`), `js/attachments.js` sends chosen, dropped and pasted files one by one to `/api/app/tasks/{id}/attachments`. A download is always `attachment` with `nosniff` and a sandbox CSP; a page, SVG or script goes out as bytes. GDPR: the export names the files, the erasure goes by the cascade of the person.
- **Import from Todoist** (`Services/Import`, page `/Account/Import`, linked from the shell's `/Account/Data` and in `_MatDoSettingsNav`): `TodoistReader` (pure: the CSV of a
  project or a backup ZIP, its limits, attachments as links) → `TodoistImportService` (one transaction, personal projects, a taken name gets "(2)", the inbox into the person's inbox). The words of a
  date go through the parser of the quick add, before it `TodoistPhrases` ("every jan 27", "every morning", "every last day" …); words that are not understood completely give no
  date, never half a rule. The result (`TodoistResult`: numbers, tasks to check) is the JSON of a `ListImport` with the source `todoist:<id>`, the page shows it by `?id=`. Todoist leaves
  out the start of a repeat, colours, sub-projects and completed tasks. Tests: `TodoistReaderTests`, `Platform/TodoistImportTests`.
- **Shell**: the menu switcher sits at the foot of the menu (`mat-nav__switch--foot`): *tasks*, *settings* (`/Account/*`), *admin* (`/Admin/*`, admins only); `MenuService.AreaOf` picks the panel by the address. New settings pages go into the settings panel of `_Menu`, admin pages into the admin panel – no tabs for them.

- **Database**: PascalCase tables and columns, `Id` BIGINT, `CreateDate/CreateUserId/UpdateDate/UpdateUserId` everywhere, `UpdateState` (0 deleted, 1 created, 2 updated) where soft delete makes sense,
  a `Token` (uuid) where a key is a secret. Dates of tasks are `DateOnly`/`TimeOnly` in the person's zone ("floating", like Todoist); moments are UTC.
- **GDPR**: `Services/Auth/AccountDataService` – `ExportAsync` (Art. 15/20: everything about the person as JSON, also what is in the bin, the connected apps and their sign-ins, never a secret: no hash, token or key) and `EraseAsync` (Art. 17: deletes for good with `ExecuteDelete`, not the soft delete; team projects go to another member, a team keeps an owner, a team without others goes with its projects). Page `/Account/Data` (password, not the last admin); the admin delete of a user uses the same erasure. A new table with data of a person goes into both.
- **Platform (MatDesign docs/PLATFORM.md, contract 2, the app model docs/APP-MODEL.md)**: `/api*` comes from MatPlatform; MatDoPlatform only describes and asks the services (no DbContext in the web layer). MatDo consumes only `identity.oidc` and runs without any variable; a new figure for a home screen is a widget made of existing tiles (no code per shell). `MAT_PUBLIC_URL` wins over the stored public address everywhere (`InstanceService.PublicUrlOf`: webhooks, push) and fixes it on the page and in the API. `MAT_API_KEY` for the key; with `MATIDENTITY_AUTHORITY` the sign-in page challenges MatIdentity (local form with `?local=1`, also `?signedOut=1`, `?ssoError=1`, `?denied=1`, `?link=1`). An account with the address of a MatIdentity person is linked only after its own password (`MatIdentityPendingLink`); `User.ExternalSubject`, `UserSession.IdentityToken`/`IdentitySessionId`; the back-channel logout revokes sessions by sid or sub. MatDo sends no mail, so no `MATSMTP_*`.
- **Security**: a project/task the person may not see answers 404. CSP without inline script/style. Webhook token = the secret (renewable). Registration answers do not tell who has an account
  (team add uses one message for "no account" and "already member").
- **Merge per field** (the pages that edit a record: Tasks/Edit, Projects/Edit, Labels/Edit): the form posts the values it showed (`Shown`, JSON of the page's `Fields()`, `FieldMerge.Write`) and the record's `UpdateDate` as the base (`ShownStamp`). On save `FieldMerge.Theirs` names the fields the person left as shown while the record has another value now: they keep the stored value (a device's change stays), a field the person changed wins (Tasks/Edit: date, time and repeat are one field, the date in words is always a change, labels are the person's own); the flash `Common.SavedMerged` says both changes are in. A new field of such a page goes into its `Fields()` and its merge. Tests: `FieldMergeTests`, `Platform/TaskPageTests`.
- **Names**: a project's name is unique (case-insensitive, archived ones count, not the inbox) among the owner's personal projects, a team project's within its team (`ProjectService.NameTakenAsync`); a section's within its project (`SectionNameTakenAsync`). Pages say so at the field (`Projects.Taken`, `Sections.Taken`), the API for apps answers 422 `name` (`sections` for two of one name in `POST projects`); only a new name or team is checked. Sections are ordered on Sections/Edit with Move up/down (`MoveSectionAsync`, numbered 1, 2, 3 …), not a typed number. Labels were unique per person already (`Labels.Taken`).
- **Forms**: a second submit button (Delete) posts to `ButtonRowTagHelper.HandlerUrl` – the query of the page (`?id=5`) plus `handler=`; a bare `?handler=X` drops the id.
- **UI (MatDesign)**: CRUD = list page (toolbar above: search, filter, sort; table; pager directly under; list actions left below) + separate create/edit page with buttons Save, Back, space,
  Delete. Icons via `Ui.Icon` (toolkit sprite + `wwwroot/img/app-icons.svg`). Dependent fields `show-if`. Every `td` has `data-label`. Several controls of a kind per page get their ids from the model.
- **Code**: Microsoft C# conventions, file-scoped namespaces, English identifiers/comments, German UI texts only in the catalog. Posted texts are never null.
- **Git**: commit under the user's name only, never a Claude/Anthropic co-author trailer or "generated with" line. Branches `main` (release) and `dev` (nightly).
