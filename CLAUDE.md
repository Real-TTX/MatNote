# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatNotes is

A multi-user notes app. Notes live in **folders** and have a **type**: rich text, plain text, markdown, Word (DOCX), Excel (XLSX), PDF or any other file. Notes can carry **tags**,
can be **exported** in other formats and can **link to other notes** (when a note is exported, the linked notes are copied into it). Notes and folders are **shared** with one
user (read or edit) or with anyone who has a link (anonymous, read only, optional password and expiry). Sign-in is local, with optional **TOTP** (authenticator app + recovery
codes). An administrator manages accounts and the **backups** (schedules with retention, to a folder or straight to a NAS over SMB).

**Privacy is the product.** A user never sees another user in the UI: no user list, no autocomplete, no avatars of others. Sharing with a user needs their exact user name. An
administrator manages accounts but has **no access to the notes of others** (`AccessService`). A shared note shows the display name of the sharer, nothing else.

Stack: ASP.NET Core on **.NET 10**, C#, **Razor Pages**, EF Core + **PostgreSQL**, the **MatUi** toolkit of the sister project MatDesign (the NuGet package `MatUi`, `$(MatUiVersion)`:
CSS, one script, an icon sprite under `/_content/MatUi/` and its Razor helpers; never a copy), plain JavaScript, no build step. Docker-first. Web port **2301**. UI language: English (the product also speaks German, see "Texts" below).

## Product and shell (MatDesign docs/PRODUCT-MODULES.md, docs/CLOUD-MODULE.md)

MatNote is two things in one repository: **the product** `src/MatNote.Web` (a Razor class library: its data `NoteDb` in the schema `matnote` with its own
migrations, the business layer, the pages of notes, folders, tags, shares, trash and link shares, its scripts and styles under `_content/MatNote.Web/`) and
**the standalone shell** `src/MatNote` (the deployable: `Program`, accounts, sessions, sign-in with TOTP, setup, account and security, administration of users,
backups and the System page, the layout with MatNote's brand, the PWA, `/health`). MatCloud hosts the same product through the adapter
`src/MatNote.CloudModule` (as the packages `MatNote.Web` + `MatNote.CloudModule`). A feature of MatNote lands in `MatNote.Web`. Rules (tests in
`tests/MatNote.Tests/Product/ArchitectureTests.cs`):
- **MatNote.Web knows no host**: no reference to MatCloud or the shell. It asks the seam `Hosting/INoteHost` (who acts as a `NoteActor`, the base path, the
  layout, the look and the host's MatUi for its own layouts, the connection, the zone, the limits, the public address, the one person a share names by the exact
  sign-in name), implemented once per host (`src/MatNote/Platform/StandaloneNoteHost.cs`). Pages read the person through `CurrentPerson`; below the pages
  (Services/, Data/, Hosting/) nothing touches the request – page helpers that do (`NoteLinks`, `PublicShareAccess`) are in `Controls/`.
- **A person** is `matnote."Person"` with the host's account id, sign-in name and display name (`PeopleService`, made before every page of MatNote by
  `PersonPageFilter` and when a share names a person); every table of MatNote points to it. The shell's `User` keeps the account. `PersonDataService` gives the
  shell the numbers of a person and the erasure of an account's notes; `NoteHousekeeping` empties the trash.
- **Addresses are free of a fixed base**: `asp-page`, or `N.To("/Notes/View?id=5")` / `N.Base` (`NoteLinks`, injected as `N` in `_ViewImports`), `To(...)` in
  page models, `MatNoteHost.base` / `MatNoteHost.page()` in scripts (`js/host.js`, from `#mn-shell[data-matnote-base]`). A link stored **in a note's text**
  keeps its form `/Notes/View?id=42` with `data-note-id` (`NoteLinkForm`): data, rewritten by the id wherever a text is shown.
- **Layouts**: MatNote's pages are drawn in the host's layout (`INoteHost.Layout`, a `_ViewStart` in each folder of the product: a host's `Pages/_ViewStart`
  must never decide); the host's layout draws `_NoteHead` (stylesheet), `_NoteMenu` (MatNote's items of the menu, inside the host's `<ul>`) and
  `_NoteScripts` (icons, `#mn-shell`, anti-forgery token, scripts) after MatUi's script. The note pane (`_NoteLayoutEmbed`) and link shares
  (`_NoteLayoutPublic`) are MatNote's own layouts with the host's MatUi (`INoteHost.Look`). Every shared partial of the product is called `_Note…` (a host's
  partial of the same name would win).
- The standalone MatNote takes MatNote.Web as a project; **the shell has no line for MatCloud**.
- **The adapter** `src/MatNote.CloudModule` (`NoteModule : ICloudModule`, app `note`, home `/Note`) compiles against MatCloud's contract `MatCloud.Modules` and the
  product (which brings MatUi) only (`$(MatCloudModulesVersion)`, PrivateAssets="all", GitHub Packages through `nuget.config`):
  `CloudNoteHost` (MatCloud's Actor → NoteActor, the names from the account the person filter read, `FindToShareWithAsync` → the person a share names, MatUi's
  `UiAssets` for MatNote's own layouts), pages under `/Note` (`PrefixPages`), the API for apps `/api/v1/note` behind `IDeviceRoutes.ForApp`, the live list
  `/live/note`, `NoteCulture` (the host's language as UI culture), `NotePersonFilter` (app on, pages for browsers only, person, the move of the old items at the
  first visit: `NoteCloudImport` under `IGeneralSync.ChangeAsync`, removed after 90 days by `MaintainAsync`), `NoteRedirects` (old `/Note/View?key=`,
  `/Note/Edit?key=` through `matnote."LegacyId"`), "In MatNote öffnen" at the Drive's files (`FileHandlers`, `Pages/NoteFile/Open` at `/Note/File`), erasure = `PersonDataService.PurgeAsync`. No collection of the general sync (`SyncCollections` empty).
  Tests: `tests/MatNote.CloudModule.Tests` (the contract's host services as fakes, `FakeCloud`). Workflow `module.yml` publishes `MatNote.Web` +
  `MatNote.CloudModule` with one version (`MatNoteModuleVersion`) and tags `MatNote.Module/v<version>`; a change of the module needs a new version.
- **The API for apps** (`Api/NoteApi.cs` = routes, `Services/Apps/NoteAppService.cs` = rules, docs/APP-API.md): ThixNote's sync – the change feed of the person's own notes
  and folders by revision (microseconds of `UpdateDate`), writes with `base` (409 with `current`), protected notes as their `.txts`, `shared` (folders as a tree, notes with their shared folder), `legacy-ids`, and sharing (`Services/Apps/AppShareService`:
  `notes|folders/{id}/shares`, `POST|PUT|DELETE shares`, kind `person` or `link`). The rules of a share are ONE set in `ShareService.SaveAsync`/`StopAsync`, used by
  the page Shares/Edit and the API alike (never a second copy in a page). `GET me` names the server (`NoteAddresses.ServerKind`: `matnote`, MatCloud `matcloud`). The host maps
  it behind its device guard (MatCloud: `/api/v1/note`; the standalone shell: `/api/apps/v1`, see "The shell's device sign-in"). `Note.UpdateSource` = the device that wrote it last.
- **The shell's device sign-in** (docs/CLOUD-MODULE.md 6.1, as MatDo's; the shell's, never the product's): `Platform/AppsApi.cs` maps `device/start` + `device/poll`
  (anonymous, 30 a minute per address) and MatNote.Web's `MapNoteAppApi` at `/api/apps/v1` behind the bearer scheme `AppTokenHandler` (`mno_…`, only for that
  group: a token never opens a page, a cookie never the API; 600 calls a minute per token; an endpoint filter makes the person). `Services/Devices/AppDeviceService`
  (codes `WXYZ-1234`, only SHA-256 of device code and token kept, a token once, same client + device name replaces), pages `Account/Apps` ("Connected apps",
  Disconnect) and `Account/Apps/Link` (allow/deny, behind the sign-in). The token sets `CurrentUser.Snapshot` and `CurrentUser.Device` → `NoteActor` with the
  device's name. Tables `public."AppDevice"`, `public."AppDeviceCode"`: named with their schema and **without a foreign key to `User`** (an old backup must
  restore: `pg_restore --clean` drops `User`), migration `AppDevices` hand-written with IF NOT EXISTS (a restore of an old backup leaves them standing); a restore
  disconnects every app, switching off or deleting an account its apps. Tests: `tests/MatNote.Tests/Platform/DeviceSignInTests` (the whole shell on a throwaway
  PostgreSQL, collection `Shell`: one at a time).
- **Live**: `NoteSignals` (singleton, in memory) – a number per person, raised by `NoteDb` after the commit of every change of notes, folders, shares; `js/live.js`
  long-polls `<BrowserApi>/revision` (`NoteAddresses`, standalone `/api/note`) and fires `mn:refresh-list`. MatNote's pages use `_NoteLayout` inside the host's
  layout (it brings `_NoteScripts` in the section Scripts; the standalone layout draws them itself only on the shell's own pages).
- **ThixNote.Domain** (NuGet from GitHub Packages, `$(ThixNoteDomainVersion)` in `Directory.Build.props`, `nuget.config`: set `NUGET_AUTH_TOKEN` to a token with
  read:packages; CI and the Dockerfile pass the `GITHUB_TOKEN`) is the one source of the format of a protected note and of MatCloud's sync items: never copy it.
- **Protected notes** (`NoteType.Protected`, docs/CLOUD-MODULE.md 1.2): the note's file (`NoteFile`) is a ThixNote `.txts`; only the browser opens and saves it
  (`js/note-crypt-core.js` = the format, held to the package's `fixtures/encryption.json` by `ProtectedNoteTests` in Node; `js/protected.js` = the page; partials
  `_NoteProtected`, `_NoteProtectDialog`; JSON endpoints `Notes/Protected`). The server only checks the form (`ProtectedNotes.IsWellFormed`, through the package) and
  keeps nothing readable: protecting (owner, Markdown or plain text, no attachments) deletes the history and the links, no search text, no attachments, a plain save
  over it is refused (`Opened` of the edit form, the stamp), removing the protection is a deliberate action and gives Markdown. A `.txts` upload/import/copy stays protected;
  exports give the encrypted file; a link share never decrypts it.
- **Texts** (docs/CLOUD-MODULE.md D1): every text a person reads in `MatNote.Web` comes from its catalog `Resources/Texts/<Area>.json` (embedded; a key
  `Area.Thing` → `{"en": …, "de": …}`, a file holds only its own area's keys, placeholders `{0}` the same in both languages). Views use `@L["Notes.Edit.Save"]`
  (`L` from `_ViewImports`; `.Value` where a string is needed: `ViewData["Title"]`, TempData), code `Text.T("Messages.X", arg)` (`using MatNote.Localization;`, no
  global using: OpenXml has a `Text` too), scripts `MatNoteHost.t('Js.X')` from the `Js.*` keys that `_NoteScripts` writes as `<script type="application/json" id="mn-texts">`.
  The language is the request's UI culture (`Languages.Current`: German for `de`, else English); the product never asks a host. MatCloud sets German; the
  standalone shell stays English and its own pages are English only – `MATNOTE_LANGUAGE=de` shows the product's pages in German to look at them (the shell has
  `InvariantGlobalization` with `PredefinedCulturesOnly=false`, so a culture "de" exists with invariant data; `Languages` reads its name). Lists built once
  (`static readonly` choices) would freeze the first request's language: build them per request. Counts with a noun: `ToolbarModel.Noun`/`NounOne` are plain words ("notes"/"note": MatUi counts). MatUi's helpers speak the same language (their own catalog, `UiTexts`).
  `Product/TextCatalogTests`: every key in both languages, one file per key, same placeholders, every key used exists and every key exists for a use, and a
  scan of the product's cshtml for English of its own (text nodes and the attributes a person reads). Names the exporter writes and the importer reads back
  (`<Note> - attachments/`, `matnotes-folder.json`) and file-format structure stay English.
- **Convert to Markdown** (docs/CLOUD-MODULE.md 6.4, D9): `Services/MarkdownConversion.cs` – the owner's rich text note (Notes/View, handler ConvertMarkdown) or every
  rich text note of a folder and its subfolders (Folders/Edit, a card when there are any) becomes Markdown through the export's model
  (`DocMarkdown.Render(doc, noteLinks: true)`: note links stay `[Title](note:ID)`); the rich text is kept first as a version `VersionKind.BeforeConversion`.
  A version keeps the type of its state (`NoteVersion.Type`, null = older rows: the note's type); putting one back puts its type back. **Markdown is the
  default type of a new note** (Notes/Edit, and the new note of "Add to a note").
- **Notes as files** (docs/DRIVE.md, the plan of the Drive connection): `Services/Export/NoteFileTree` (which note has which path) and `NoteFileLinks` (a link by id ↔ the
  relative path of the file) are the one place for this, pure; the archive, the readable export, the import and later the Drive sync use them. A text goes out and comes
  back unchanged (`Export/NoteFileLinksTests`).
- **The notes on a Drive** (docs/DRIVE.md step 2, `Services/Drive/`, page `Connections/Index`): a person connects a MatCloud or a MatDrive (both answer `/api/v1/drive`), and
  `DriveSyncWorker` keeps their Markdown, plain text and protected notes and the files there the same, both ways (`DriveSync` = MatNote → Drive, `DriveSync.Incoming` =
  Drive → MatNote; each side is compared with the last sync, the row `DriveFile`). Only where the host sets `NoteAddresses.DriveConnections` (the standalone
  shell; MatCloud with `HostDrive`: the Drive of the account itself, no sign-in, `CloudDriveClient` in the adapter on `ICloudDrives` of MatCloud.Modules 1.7). Rules: no text is ever lost (both wrote = both stay), never touch what is not MatNote's, ask before many files go, a note that gets a password leaves no
  readable file, no title, path or text in the log (the HTTP client has no loggers). A change of `DriveSync` runs `DriveSyncTests` and `DriveIncomingTests` with a database (`MATNOTE_TEST_DB`, once with `MATNOTE_TEST_SEEDS=5-64`) and
  `tests/e2e/drive.mjs` against a throwaway MatDrive.
- **The move of another store's notes** (`NoteImportService`, docs/CLOUD-MODULE.md 1.4): MatCloud's items of the app `note` (`folders` = paths, `notes` = ThixNote.Domain's
  `NoteData`) become the person's folders, Markdown/plain text/protected notes, with the item's time, once per person and source (`matnote."NoteImport"`), the old keys
  in `matnote."LegacyId"` for 90 days (the housekeeping forgets them). Tombstones and the marker `"unprotected"` are not taken; what cannot be taken is counted.

## Build / run / test

- **Build:** `dotnet build MatNote.slnx` (note: `.slnx`). SDK 10 (`global.json`). Expected: 0 warnings, 0 errors.
- **Tests:** `dotnet test` (xunit; no Docker needed for the unit tests).
- **Run / test the app: always rebuild the container and redeploy the stack** (project rule): `./scripts/redeploy.ps1` (`-Clean` also removes the volumes: empty database, setup
  assistant again). Dev stack: `docker-compose.dev.yml` = `matnote` + `postgres` + `pgadmin`; app on **http://localhost:2301**, pgAdmin on 2302 (no sign-in, database password
  `matnote`). CSS, JS and cshtml are baked into the image: rebuild after a change. The dev network has an explicit subnet (`10.253.23.0/24`): this PC runs out of Docker address pools.
- **Release stack:** `docker-compose.yml` = `matnote` + `postgres`, image `ghcr.io/real-ttx/matnote`, two volumes (`matnote-data`, `matnote-db`). Keep it that simple.
- **Real tests are end to end** (`tests/e2e`: `npm install`, then `node run.mjs http://localhost:2301`; Playwright with its own headless shell – never an
  installed Edge or Chrome on Windows): look at the screenshot instead of trusting computed styles. Without the container: `dotnet run --project src/MatNote`
  with `MATNOTE_DB`, `MATNOTE_DATA` and `ASPNETCORE_ENVIRONMENT=Development` (only then does `dotnet run` serve the library's `_content/` files).
  Check 390 px (phone) and dark mode for every new page. Git Bash: `MSYS_NO_PATHCONV=1` for arguments that start with `/`. Write files with the editor tools, not with heredocs that
  contain apostrophes or backticks.
- **Migrations:** MatNote's data `dotnet ef migrations add <Name> -p src/MatNote.Web -s src/MatNote.Web -o Data/Migrations --context NoteDb` (schema `matnote`,
  history `matnote.__EFMigrationsHistory`, run by every host); the shell's accounts `dotnet ef migrations add <Name> -p src/MatNote -s src/MatNote -o Data/Migrations --context AppDbContext`
  (schema public, its history named `public.__EFMigrationsHistory`: the database user is called `matnote`, so `search_path` would find MatNote.Web's first).
  At start-up the shell's run first (its `MoveToMatnote` moved the old tables into `matnote` once and marked MatNote.Web's `Initial` as done), then MatNote.Web's.
  `Product/MigrationTests` (PostgreSQL in `MATNOTE_TEST_DB`; CI has a postgres service, a computer a throwaway container on ve-docker-2) compares the moved
  schema with MatNote.Web's own, moves a database of real shape there and back, and restores a backup from before the move.

## Map

```
src/MatNote.Web              THE product (namespaces MatNote.*): Hosting/ (INoteHost, NoteActor, NoteLook, MatNoteWeb = AddMatNoteWeb/AddMatNotePages/
                             MigrateMatNoteAsync/PageNames/PrefixPages, PersonPageFilter, NoteAssets, Clock), Data/ (Entities incl. Person, NoteDb, Audit, Migrations),
                             Services/, Controls/, Pages/ (Notes incl. Home = "/", Folders, Tags, Shares, Trash, Public, the _Note… partials and layouts),
                             Resources/app-icons.svg (embedded), wwwroot/css, wwwroot/js. Below: where a file of the product is named src/MatNote/..., read src/MatNote.Web/...
src/MatNote                  the standalone shell: Program, Infrastructure, Data/ (ShellEntities: User, UserSession, BackupRun; AppDbContext; Migrations),
                             Platform/StandaloneNoteHost, Services/ (Auth, Backup, Config with ShellClock, Assets), Pages/ (Account, Admin, Error, _Layout, _LayoutAuth, _Menu), wwwroot (img, favicon)
  Program.cs                 composition root: services, cookie auth, razor pages conventions, middleware
  Infrastructure.cs          DatabaseInfo, HealthCheck (--healthcheck for Docker), Database.MigrateWithRetry, SetupRedirect, ForcePasswordChange, SecurityHeaders (CSP: no inline script/style),
                             MaintenanceService (old sessions, trash), EmptyStringBinderProvider
  Data/                      Entities.cs (all tables), AppDbContext.cs (PascalCase tables, audit columns, soft delete in SaveChanges), Migrations/
  Services/Config/           AppPaths (/data/config, keys, tmp), ConfigStore<T> (one JSON file), AppConfig + SecretProtector + Clock
  Services/Auth/             CurrentUser, PasswordService, TotpService (RFC 6238 + recovery codes + QR), SessionService (sessions in the DB, cookie carries the token), LoginService, UserService
  Services/AccessService.cs  who may see/change what (owner, shared read/edit, link shares), FolderTree
  Services/Export/           contracts of the exporter/preview (Contracts.cs) and their implementation: every text note is read once into a small document model (Doc*.cs) and written to txt, md, html, rtf, docx, pdf;
                             links to other notes are inlined on that model (only through the NoteResolver: never a note the person may not read); NotePreview = sanitizer (HtmlSanitizer), RenderText, Docx/Xlsx previews, search text;
                             INoteFileStore reads file bytes and tag names; PDF generation is serialized by a lock (QuestPDF breaks when two run at once); registered by AddExport()
  Services/Backup/           backups: BackupConfig (config/backup.json: targets, schedules), IBackupTarget (FolderTarget, SmbTarget over SMBLibrary), Retention (pure), ScheduleCalculator (friendly fields -> cron,
                             next run), BackupArchive (zip: manifest.json, database.dump, config/, keys/), BackupService (one gate for backups AND restore), BackupScheduler (30 s loop), RestoreService
                             (pg_restore --single-transaction); registered by BackupRegistration.AddBackup(); pages in Pages/Admin/Backups (Backups, Runs, Schedules/, Targets/, Restore)
  Services/                  Ui (icons, logo, helpers), MenuService (folder tree of the menu), Assets (sprites, hash), Features.cs (DI registration)
  Pages/Notes/Index          the list. Layout "split" (default, from 1100 px up): list at the left, the note in an <iframe name=note-pane> at the right; layout "list": a page per note (the cookie mn.layout,
                             set by ?layout=). The frame loads Notes/View, Notes/Edit or Notes/Pane with ?embed=1: _ViewStart then picks _LayoutEmbed (no menu). AppPageModel.Embed/EmbedValue/EmbedQuery keep
                             embed=1 in addresses and redirects (Edit.cshtml also posts a hidden embed field, because a button with its own formaction loses the query). embed.js sends the list a
                             postMessage after each load (which note is shown): app.js marks the row, keeps ?id= and fetches the rows again. Links that leave the note get target=_top.
                             autosave.js (Edit, text notes): posts the form to the handler Autosave after 1.2 s, JSON back; a new note is created by the first save with a title; Stamp (microseconds of
                             UpdateDate, sent as text: too big for a script number) refuses to overwrite a newer save (409). The Save button stays. The split page is full width (no max width) and its list is
                             a compact <ul class="mn-notelist"> (the list layout keeps the table). In the pane (no cards) the edit mode mirrors the view, top to bottom: pane bar (title: an input in edit mode, form="note-form";
                             autosave state, Save now, mode switch, Delete), details (view: type/folder/tags; edit: folder/tags/favorite in one line), ribbon (view: the action buttons; edit: the formatting bar), text.
                             mn.mode (cookie, set from the pane by app.js) = the mode the next note opens in. Links: editor.js has [[ (list after the cursor), Ctrl+click / the little bar over a link (open,
                             remove), chips for plain text. The lists to link (the [[ list, the dialog "Link to a note", "Add to a note") say under a note where it is linked already: Notes/Lookup gives
                             linked + linkedIn (other notes that link to it, ONLY notes the person may see, never the note that is written: the editor checks its own text) and with mine=true contains (the target
                             links to the note already). A search in an open folder (?folder=&q=) covers the folder and all its subfolders; without a search the folder lists only its own notes. "Linked notes in the text" (View) is rendered by the server where the export puts them (INotePreview.RenderWithLinkedAsync, cookie mn.inline).
                             contextmenu.js (every page with the menu): right click / menu key on a note row or a folder entry of the menu opens a .mat-menu with what the pages already offer (open, edit, share,
                             favorite, new subfolder ...): it decides nothing, the server checks every address. A row says what is allowed with data-own / data-can-edit / data-fav / data-file = "true" (Razor writes
                             data-x="" for a null, so test the value, never hasAttribute). filedrop.js (Notes/Index): "Upload files" and files dropped on the list make one note per file in the open folder (the same POST as
                             the new-note form, Kind=File). Attachments: any number of files per note (tables NoteAttachment + NoteAttachmentFile, AttachmentService; page Notes/Attachment = download GET, handlers
                             Upload/Delete, JSON; Public/Attachment for link shares that allow exports); partial _Attachments under the text in View and Edit (same place), attachments.js uploads (button or drop on
                             the page) and removes; a note has at most 50, each up to the upload limit; always delivered as a download. Exports take them along when asked (ExportOptions.IncludeAttachments, checkbox "Include the attachments" / the switch of the folder export): one note becomes a zip (the file + attachments/), a folder zip gets "<Note> - attachments/" next to each note; the attachments of linked notes that are copied in are not included. "Copy to clipboard" in the export dialog (app.js, data-export-copy; also in the link share) fetches the same export as text (Txt, Markdown, Html, Rtf, Csv, Json; hidden for Word/PDF) and copies it; a web page is copied formatted (body as text/html, whole page as text/plain). A note can have any number of link shares (each its own address, password, end,
                             label): Shares/Edit lists them with copy buttons.
                             Own notes from read-only ones (a shared collection of snippets stays read-only and is never copied): compose.js ("Add to a note" in the note ribbon and the right-click menu) puts a LINK to the
                             note at the end of one of the person's own text notes or of a new one (POST Notes/Reference, JSON; the target must be the person's own text note, Lookup?mine=true lists them); the page and
                             the export show the current text of the snippet where the link is. The target picked last is offered first (localStorage mn.compose.target).
  (package MatUi)            the controls: <mat-field>, <mat-buttons>, <mat-table>, <mat-tabs>/<mat-tab>; partials _MatToolbar, _MatPager, _MatFormSummary (ToolkitRuleTests: never a copy)
                             A link to a FOLDER (Public/Share) looks like a file explorer: folder tree of the share at the left (_PublicTree, only folders inside the shared one; hidden below 900 px), an address bar, then
                             the content of the open folder, folders first, then the notes (.mn-files; the type and date move under the name on a phone); a note opens beside the same tree. ?folder= outside the share falls back to its top.
                             Folder export / import (Folders/Export, Folders/Import; Services/Export/FolderArchive + Services/FolderImporter): "MatNotes archive" = the readable zip (notes as .html/.md/.txt, files as they are,
                             "<Note> - attachments/") + matnotes-folder.json (ids, parents, types, tags, favorites, attachments). FolderArchive.Read turns ANY zip into an ImportPlan (pure, tested: with the manifest it
                             restores, without it directories = folders, files = notes; limits: 20000 entries, 1 GB, one file up to the upload limit; names with .. or a leading dot are refused); FolderImporter writes the
                             plan as NEW notes of the signed-in person (SaveAsync: sanitized, searchable, tags), links point at the new ids in a second step, links out of the archive lose their target, a folder deeper
                             than 12 levels is merged into the one above, a plain zip with loose files goes into a folder named like the zip. Dates are not kept (the import is a new save).
                             Drag OUT (dragout.js): a note row or a folder of the menu starts a drag with DownloadURL (Chromium saves the file on the desktop / in a folder: a text note as .html/.md/.txt through
                             Notes/Export?raw=true, a file note as itself, a folder as <name>.matnotes.zip through Folders/Export?download=true&mode=Archive) and the address as text/uri-list. Dropped on a list
                             (filedrop.js) a .matnotes.zip is imported there, other files become notes. Between two MatNotes instances the file on the desktop is the vehicle (a page cannot read the other instance).
                             Parameters: {{name}} / {{name|default}} in a text (Services/Export/Parameters.cs, params.js). Copy (the text as shown, linked notes included), export as a file (the dialog asks, the values go
                             as p_<name>=value into ExportOptions.Parameters and are written into every format incl. the copied-in notes) and Copy to clipboard ask for the values first (last values offered again,
                             localStorage mn.params; cancel = nothing happens). A note without placeholders is not touched; a placeholder split by formatting (bold inside) is not found. The export dialog opens with Markdown
                             and remembers format, linked and attachments (localStorage mn.export). The rich text editor (editor.js) keeps the kind of the block whose text stays when a deletion joins two blocks, and Backspace
                             at the start of a heading/quote/code block makes it a paragraph.
                             Duplicate (Services/DuplicateService, duplicate.js; POST Notes/Duplicate, Folders/Duplicate, JSON): only what the person OWNS (a shared note is built on with links, not copied). A note: "(copy)" after the
                             title (then "(copy 2)" ...), same folder, tags, attachments, file bytes; a folder: the road of an export + import kept in memory (FolderArchive + FolderImporter with RootName and KeepOtherLinks: links
                             inside the folder point at the copies, links to other notes stay). Buttons: note ribbon, folder page, right-click menu, and in the edit mode the pane bar (an icon) and the button row of the page (duplicate.js saves what is unsaved first: window.mnSaveNow; a note that was new takes its id from body[data-note-id]). Paste in the rich text editor (editor.js pasteHtml) keeps the formatting in the editor's own terms: the tags of NoteSanitizer (bold, italic, underline, strike, h1-h4, lists, quote, code, links http(s)/mailto and note links, tables, hr); a style of Word/Google Docs (font-weight, font-style, text-decoration) becomes the tag, the <b style="font-weight:normal"> wrapper of Google Docs is no bold, h5/h6 become h4; fonts, colours, classes, pictures, scripts go. Ctrl+Shift+V pastes plain text. The Copy button of a rich text note copies the DESIGN too (text/html + text/plain,
                             app.js copyRich: links lose the embed layout; without the clipboard api the selection of an offscreen copy is copied).
                             History (Services/NoteVersionService + VersionPolicy, Pages/Notes/History; table NoteVersion): the state a save of a TEXT note replaces is kept as a version when the policy says so - the first
                             change, somebody else is about to replace it, a pause of 5 minutes came before this change (= a new sitting), 30 minutes since the last snapshot; never twice within a minute; NOT at every
                             autosave. Kept: 80 automatic + 50 saved-on-purpose per note. A person can save a version with a name, compare one with the text now (line diff of the plain text, TextDiff), see how it
                             looked and put it back (what is there now is kept first as "before a restore"; the usual save runs, so editors see a 409 and reload). Only for someone who may edit; "who" is You / the
                             owner by name / "Another editor" (editors never learn each other's names; the owner sees names). History is a TAB (and an icon in the pane bar), never a button.
  Pages/                     Razor Pages: Account/ (sign-in, TOTP step, setup, account, security), Notes/, Folders/, Tags/, Shares/, Trash/, Public/ (link shares, anonymous), Admin/ (Users/, Backups/, Settings/ = the System page; the folder is not called System because the namespace would hide System.*)
  wwwroot/css/app.css        the accent (orange) and the few app-only styles (prefix mn-);  wwwroot/js/app.js, editor.js: the few app-only behaviours
tests/MatNote.Tests          unit tests
```

## Conventions

**Database (PostgreSQL = logic, JSON files in /data/config = configuration)**
- Tables are PascalCase and singular (`User`, `UserSession`, `Note`), the key is always `Id` BIGINT, every record has `CreateDate`, `CreateUserId`, `UpdateDate`, `UpdateUserId`
  (filled by `AppDbContext.SaveChanges`). A record with `UpdateState` is deleted softly (0 deleted, 1 created, 2 updated): `db.Remove(x)` becomes `UpdateState = 0`, a query filter hides it.
  A table with a secret in its address has a `Token` (uuid), e.g. `UserSession.Token`, `Share.Token`.
- Dates are UTC in the database and shown with `Clock.Format` (zone from `TZ`/the System page).

**Security**
- Every query for notes goes through `AccessService` (`VisibleNotesAsync`, `FindNoteAsync`). A note the person may not see answers 404, exactly like one that does not exist.
- The CSP forbids inline script and inline style; `matui.js` needs none. Rich text is sanitized on save and on render. Uploaded files are served as downloads (only PDF inline, with `sandbox`).
- Passwords: PBKDF2 (ASP.NET `PasswordHasher`); TOTP secrets and NAS passwords are protected with the data protection keys (`/data/keys`); sessions are rows in `UserSession`.

**UI (MatDesign rules, see `../MatDesign/CLAUDE.md` and its `docs/ADOPTING.md`)**
- Pages are built only from `mat-*` classes: no inline styles, no inline scripts, no event-handler attributes, no literal colours outside `app.css`'s accent. App-only classes start with `mn-`.
- CRUD = a list page and a **separate** edit page (no modal editing). A list has its **toolbar above** (search, filter, sort: `_MatToolbar` + `ToolbarModel`), the table, the **pager directly under**
  it (`_MatPager`), then the list actions left-aligned (`mat-actions`). **Delete lives on the edit page**, separated by `mat-btn-row__spacer`. Buttons: positive to negative (`Save`, `Back`, space, `Delete`) via `<mat-buttons>`.
- **Tabs or buttons?** What is a part of one item and has a page of its own is a **tab** (`_ItemTabs`: a note has View | Edit | Sharing, a folder Folder | Sharing; in the note pane the same three are the switch of
  the pane bar). What only does something (copy, export, favorite, download, delete, back) is a **button**. Never a button that really opens another aspect of the item.
- A card with `mat-card--flush` (a list or table runs edge to edge) has NO padding in its body: text in it (an empty message) needs `mn-pad` on the body, or a `mat-empty` block.
- Every `td` has `data-label` (rows become cards on a phone). Use icons (`Ui.Icon("name")`, names in MatUi's sprite and `wwwroot/img/app-icons.svg`; a missing name is a bug).
- The look is `airy` (`data-look` on `<html>` in every layout, MatDesign rule COLOR-12).
- Dependent fields only appear when needed (`show-if` / `data-show-if`). Account, sign out and the theme button are at the bottom left of the menu.
- Controls have one code base and can appear several times on a page (ids come from the model: `ToolbarModel.Id`, `mat-field id=`).
- Mobile first: check 390 px. Scrollbars are the toolkit's (visible only while scrolling).

**Backups**
- A backup file is `matnote_<scheduleId>_<yyyyMMdd-HHmmssZ>.zip` (`BackupFileName`; every name from a page is checked against it). Retention only touches the files of its own schedule. The archive can hold the
  data protection keys (`IncludeKeys`): then it holds everything and the target must be protected like the server. A restore makes a safety backup first (schedule id `prerestore`, never deleted by retention).
- `pg_dump`/`pg_restore` are version 17 from the PGDG repository (the Ubuntu base image only has 16, which refuses a 17 server). Non-default SMB ports work through a subclass of `SMB2Client`.
- A form with a second submit handler (`formaction="?handler=Test"`) needs `asp-page="..."` on the form: otherwise after that post the form's own action keeps the handler.

**Code**
- Microsoft C# guidelines, file-scoped namespaces, `.editorconfig`. Not too many nested types; several business functions in one class are fine. English identifiers and comments.
- Posted texts are never `null` (`EmptyStringBinderProvider`); ask `string.IsNullOrWhiteSpace`.

**Git**
- Commit and push **under the user's name**; never add a Claude/Anthropic co-author trailer or "generated with" line (global rule of the user; it overrides any default).
- Branches: `main` = release, `dev` = development. Versions: release `<major>.<minor>.<build>-<date>`, development `nightly-<build>-<date>`, local `local-<date>` (`Directory.Build.props`,
  `.github/workflows/build.yml` builds and pushes the image to ghcr.io).
