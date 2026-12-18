# MatNote as MatCloud's Note module

**A design of 2026-12-12; phase 1 is built (section 4).** The owner decided on 2026-12-12 that **MatNote is the core product of MatCloud's Note module, with ThixNote as MatNote's desktop
client**, and that every MatCloud module comes from its product's repository, never as a re-implementation inside MatCloud ("Kein Spaghetti!"). The
pattern is MatDesign's [`docs/PRODUCT-MODULES.md`](https://github.com/Real-TTX/MatDesign/blob/dev/docs/PRODUCT-MODULES.md) (MatDo is its pilot); this
file says what it means for notes, where the two models of a note meet, and what has to be decided. The contract MatNote's adapter will implement is
MatCloud's `MatCloud.Modules` (MatCloud `docs/MODULES.md`).

## 0. Where we stand (read on 2026-12-12 from `origin/dev`)

| | MatNote (this repository) | MatCloud module `note` (`MatCloud/src/Apps/MatCloud.Apps.Note`) | ThixNote (desktop) |
| --- | --- | --- | --- |
| What a note is | a row: folder, type (rich text, plain text, Markdown, Word, Excel, PDF, any file), tags, links, attachments, history | an item of the general sync of one account (app `note`, collection `notes`): `NoteData` = path + text, or path + encrypted bytes | a plain file in the notes folder: `.md`, `.txt`, or `.txts` (protected) |
| Folders | rows (a tree per person, a colour) | items of `folders` (key = path), so empty folders travel | directories |
| People | many: sharing with one person (read/edit) or by link; an administrator never reads notes | one account, no sharing | one person |
| Protected notes | **none** | `.txts`: decrypted and encrypted only in the browser (WebCrypto, `note-crypt-core.js`); the server checks the form only; `ReviewSyncChange` refuses a plain push over a protected note unless it carries `"unprotected": true` | `.txts`: `ThixNote.Domain`'s `NoteEncryption` (`QNSEC1`, PBKDF2-SHA256, AES-256-GCM) |
| Shared code | nothing | `ThixNote.Domain` (package) | `ThixNote.Domain` (project) |
| UI language | English | German | German |

## 1. The decisions of this design

### 1.1 One source for the rules of a note file: `ThixNote.Domain`

MatNote takes the package **`ThixNote.Domain`** (version `$(ThixNoteDomainVersion)` in `Directory.Build.props`, GitHub Packages, as MatCloud does) and
writes no second implementation of what it covers:

- **the format of a protected note** (`NoteEncryption`): the server never encrypts or decrypts, but it refuses bytes that are not a protected note, and
  it asks the package for that (`NoteEncryption.IsWellFormed` of ThixNote.Domain 1.1: the magic, a whole header, iterations; MatNote does not know the layout). The browser code that
  opens and saves a protected note (`note-crypt-core.js`) moves into MatNote and is held to the package by its fixtures (`fixtures/encryption.json` of
  the package, run in Node by a test, as MatCloud does today). After the switch MatCloud's copy is deleted with `MatCloud.Apps.Note`: then there is one
  browser implementation (MatNote) and one C# implementation (`ThixNote.Domain`), and the fixtures keep them alike.
- **the items of the general sync** (`NoteData`, `NoteItems`: JSON, content hash): only the import of MatCloud's old items reads them (section 3). The
  content hash of a protected note is the package's (`NoteItems.HashOf`); MatNote's `NoteFile.Sha256` is the same value (SHA-256, lower-case hex).

Not covered by the package and so MatNote's own: everything about a database note (types, folders as rows, tags, links, shares, history).

### 1.2 Protected notes in MatNote: the server can never read one

A new note type **Protected** (`NoteType.Protected`): the note's file bytes (`NoteFile`) are exactly a ThixNote `.txts` file. The title, the folder and
the tags stay readable (as a file name is readable in ThixNote and in MatCloud today); the text never reaches the server.

| | Rule |
| --- | --- |
| Opening, saving | only in the browser: the password and the text never leave the page. Saving keeps salt and iterations (same password), takes a fresh nonce, decrypts the result once more before it is sent (as MatCloud's page does). The server checks the form (1.1) and the stamp of the last save (a newer save of somebody else gives 409, as for every note). |
| Protecting a note | only Markdown and plain text notes (the kinds ThixNote knows). The browser encrypts the current text with a new password and sends the bytes. The server stores them, empties the text and the search text, **deletes the note's history** (old versions are plain text) and the links the note had (`NoteLink`: the server must not keep what the text says). The page says that backups made before still hold the old text. A note with attachments cannot be protected (attachments are not encrypted). |
| Removing the protection | only on purpose ("Remove the protection"): the browser decrypts and sends the plain text with that action. The note becomes **Markdown**, as in ThixNote. A plain save over a protected note is refused, never applied: whoever had the note open as plain text keeps the text in the page and is told that the note was protected meanwhile (MatCloud's `ReviewSyncChange` rule, here as a rule of MatNote's own save). |
| Changing the password | in the browser: decrypt with the old, encrypt with the new key (new salt). |
| Search, list | the title only; no excerpt. |
| History | none for a protected note (encrypted states are not kept). |
| Attachments | none (refused while the note is protected). |
| Links | a link **to** a protected note works (its title); the text of a protected note is never inlined into another note or an export; links **in** its text are not known to the server (no backlinks). |
| Export | always the protected file itself (`.txts`), in every place an export happens (one note, a folder zip, drag out, a link share that allows exports). A `.txts` file that is uploaded or imported becomes a protected note. |
| Duplicate | copies the encrypted bytes (same password). |
| Sharing with a person | allowed: the person opens it in their browser with the password, which the owner tells them outside MatNote. |
| Link shares | the visitor sees the title and a lock, and can download the protected file when the share allows exports; the page does not decrypt (decision D4). |

### 1.3 How ThixNote syncs with MatNote: MatNote's app API

Following decision (4) of PRODUCT-MODULES.md (devices through the product's app API, clients first): **ThixNote's "MatCloud" sync becomes a sync with
MatNote's app API**, at `<cloud>/api/v1/note/…` in MatCloud (with the device token ThixNote already has, `IDeviceRoutes.ForApp(routes, "note")`) and at
`/api/apps/v1/…` in a standalone MatNote. The general sync of `note` is not kept and not mirrored into MatNote's tables (two stores of one note, and no
place for a note that several people share).

- **The notes folder stays files.** ThixNote keeps its model: every note a plain file, folders are directories. What changes is only what the folder is
  synchronised with: MatNote's notes and folders **of the person** instead of the items of one stream. ThixNote keeps its index (note id ↔ file),
  its conflict copies ("Titel (Konflikt Gerät).md") and its rule that an open note with unsaved changes is never overwritten.
- **Mapping**: Markdown ↔ `.md`, plain text ↔ `.txt`, Protected ↔ `.txts` (the bytes as they are); MatNote folders ↔ directories (empty ones too).
  Titles stay free in MatNote; ThixNote makes the file name (its `SanitizeTitle` and `MakeUniquePath`) and remembers which file is which note, so two
  notes of one title in one folder are two files, and renaming a file renames the note.
- **What ThixNote does not know** (rich text, Word, Excel, PDF, other files, attachments, tags, favourites, colours, history): kept by MatNote; ThixNote
  never sends them and never deletes them by leaving them out (every change of the API names the fields it changes). Decision D2: which of these
  ThixNote shows.
- **The calls** (to be written in step 3 like MatDo's `docs/APP-API.md`): `GET me` (who, and that the API exists: a MatCloud without the module answers
  404 and ThixNote keeps the general sync), `GET changes?since=<revision>` (notes and folders of the person with a revision above, deletions, and the
  ids that left the person's reach), `PUT notes/{id}` with the base revision (409 with the current note when it changed meanwhile: ThixNote keeps its
  conflict copy), `POST notes`, `DELETE notes/{id}` (into MatNote's trash), the same for folders, `POST notes/{id}/protect` and
  `POST notes/{id}/unprotect`, and `GET legacy-ids` (section 3). A revision per note and folder (one sequence of the schema) is added to MatNote's model
  for it.
- **Live updates.** The browser list of MatNote learns of a change by a device or by another person through a long poll on the person's revision (what
  MatCloud's `/live/note/revision` does today), mapped under `/live/note/` in MatCloud.
- **Order.** ThixNote with the MatNote client is released first; MatCloud switches second. After the switch the collections `notes` and `folders` of
  app `note` take no more pushes (an old ThixNote is told in German that it needs an update); `SyncCollections` of the adapter is empty.

### 1.4 MatCloud's existing notes move into MatNote's model

As decided for Do (decision (5) of PRODUCT-MODULES.md): **automatically at the first start** of a MatCloud with MatNote's module, per account, once, in
one transaction per account; **the old items stay read only for 90 days**, then MatCloud's housekeeping deletes them.

- **The product side** (MatNote.Web, `NoteImportService`): takes the items of one source for one person: `folders` (key = path) and `notes`
  (`NoteData` through `ThixNote.Domain`). Every folder path becomes a chain of MatNote folders of the person (empty ones too); `Title.md` → a Markdown
  note, `Title.txt` → plain text, `Title.txts` → a Protected note with the bytes as they are. Created and changed keep the item's time. Tombstones are
  not moved, nor the marker `"unprotected"` (it has no meaning in MatNote). A conflict copy is a note like every other. A row in `matnote.NoteImport`
  (person, source, when, counts) makes it run once; what could not be taken (no path, neither text nor bytes, bytes that are no protected note, a name
  that is too long: cut, and counted) is counted, never thrown.
- **Old ids**: every moved note and folder keeps its key of the general sync in `matnote.LegacyId` (kind, old key, new id, person), answered once to a
  device (`GET legacy-ids`) so ThixNote renames its index and replays what it had not sent; the rows go after 90 days.
- **The adapter side** (step 4, MatCloud): reads the items of app `note` per account with `IGeneralSync`, calls the import, and logs the counts.
  Before the rollout the import runs against a copy of server1's database on a throwaway PostgreSQL on ve-docker-2.

### 1.5 What MatNote's features mean for ThixNote

- **Sharing and several people.** A note somebody shared with the person is not the person's: it does not go into ThixNote's notes folder (files there
  are the person's, and folder sync or backups of that folder would copy somebody else's note). Decision D3: ThixNote shows them in a group "Mit mir
  geteilt" of its library, opened from the API (read only or editable as the share says), not as files.
- **The person's own notes that are shared** stay files in ThixNote; a change in ThixNote reaches the people they are shared with like a change in the
  browser (MatNote's history keeps the state before, as for every save).
- **Privacy.** ThixNote never learns other people: a shared note says the display name of the sharer, nothing else (MatNote's rule).
- **One account per installation of ThixNote**, as today: a MatCloud account is a MatNote person (1:1; `ICloudAccounts`, person id = account id).

### 1.6 The split (PRODUCT-MODULES.md section 1a, as MatDo)

| Layer | Project | Knows |
| --- | --- | --- |
| Domain | `ThixNote.Domain` (ThixNote's repository, a package) | the .NET base library |
| Product | `src/MatNote.Web` (Razor class library, packed later) | the domain, EF Core, ASP.NET Core, its seam `INoteHost`; never MatCloud, never the standalone shell |
| Adapter | `src/MatNote.CloudModule` (step 3) | `MatCloud.Modules` and the product |
| Shell | `src/MatNote` (the standalone server) | the product as a project |

- **MatNote.Web**: the data of notes in its own `DbContext` (`NoteDb`, schema **`matnote`**, history `matnote.__EFMigrationsHistory`, its own
  migrations), people (`matnote."Person"`: the host's account id, sign-in name and display name, copied from the host when the person acts), the
  business layer (access, notes, folders, tags, shares, trash, history, attachments, export, import, duplicate), the pages (Notes, Folders, Tags,
  Shares, Trash, Public link shares), its scripts and styles (under `_content/MatNote.Web/`).
- **The standalone shell** (`src/MatNote`): accounts (`User`), sessions, sign-in with TOTP, setup, account and security pages, administration (users,
  backups, the System page), the layout with MatNote's brand, the PWA, `/health`. It implements `INoteHost` (`StandaloneNoteHost`), draws the product's
  menu partial in its layout, and keeps `User`, `UserSession` and `BackupRun` in `public`. Its migration `MoveToMatnote` moves the product tables into
  `matnote` (rows, ids and sequences stay), makes `Person` from `User`, and re-points every reference to a person.
- **The seam `INoteHost`**: who acts (`NoteActor`: person id, sign-in name, display name, administrator or not, browser or device), the base path, the
  layout, the connection, the clock and zone, the limits of the installation (upload size, days in the trash), the public address (link shares), the
  people of ids, and the one person a share names (by the exact sign-in name, never a list).
- **Links and scripts** are free of fixed addresses: pages through `asp-page`/`Url.Page`, scripts through `MatNoteHost.page()` from the shell's
  `data-matnote-base`. The note links stored **in a note's text** keep their form (`/Notes/View?id=42` with `data-note-id`): that is data, and every
  place that shows a text rewrites them by the id for the page it is on (as the link shares do already).
- **Language.** MatNote's pages are English, MatCloud's are German. Decision D1.

## 2. Gap list: what MatCloud's Note does that MatNote lacks

Each item is ported into MatNote (never kept in MatCloud):

| What MatCloud's `/Note` does | In MatNote |
| --- | --- |
| Protected notes (`.txts`): open, edit, save in the browser; the server checks the form only; no plain save over a protected note | **ported in phase 1** (1.2), with protect, remove protection and change password, which MatCloud's page leaves to ThixNote |
| Notes written on a device appear in the browser | with the app API (step 3): MatNote has no devices before |
| The live list (long poll on the revision) | with the app API (step 3); MatNote's list today refreshes after the person's own saves |
| "Where it was written last" (`im Browser`, `auf ANNA-PC`) | with the app API (step 3): the device name of the actor kept on the note |
| Titles and folder names that are valid file names | not ported on purpose: titles stay free in MatNote, ThixNote makes file names (1.3) |
| Word count, excerpt cards in the list | not ported: MatNote's list and pane have their own design |
| Markdown preview while writing | MatNote shows a Markdown note rendered in the view mode; a live preview in the edit mode is a feature of its own, not a gap of the module |

## 3. Steps

Each step lands on `dev` with green CI; `main` and every rollout stay the owner's decision.

1. **Phase 1 (this work)**: this design; `ThixNote.Domain` in MatNote; the split into `MatNote.Web` and the standalone shell (the standalone MatNote
   behaves exactly as before: its tests, its end-to-end run in Playwright's headless shell); protected notes; the product side of the import.
2. **German** (D1) before MatCloud takes the module.
3. **`MatNote.CloudModule`** (after the go): the adapter (`NoteModule : ICloudModule`, AppId `note`, Home `/Note`, `DbContexts` = `NoteDb`, pages
   prefixed `/Note`, the app API under `/api/v1/note/` via `ForApp`, live under `/live/note/`, erasure and usage), the app API, the workflow that
   publishes `MatNote.Web` and `MatNote.CloudModule` with one version (tag `MatNote.Module/v<x>`).
4. **MatCloud takes the module** (`MatNoteModuleVersion`), the import at the first start, redirects of the old addresses (`/Note/View?key=…` → the
   moved note through `LegacyId`); `MatCloud.Apps.Note` stays switched off until step 6.
5. **ThixNote**: the MatNote client (1.3, 1.5), released before the server switches.
6. **Rollout** (the owner's yes): backup of server1, MatCloud with the module, the import, the clients update; then `MatCloud.Apps.Note`, its tests and
   its scripts are deleted, and the old items go after 90 days.

## 4. Where phase 1 stands (2026-12-12, MatNote `dev`)

- **The split** (1.6) is built: `src/MatNote.Web` with `INoteHost`, `NoteDb` in `matnote`, the shell's `MoveToMatnote`; the standalone MatNote behaves as before
  (unit tests, `Product/ArchitectureTests`, `Product/MigrationTests` against PostgreSQL, `tests/e2e/run.mjs` in the headless shell at 1280 and 390 px).
  One thing the move taught: the database user of the stacks is called `matnote`, so the default `search_path` (`"$user", public`) finds the schema `matnote`
  first – the shell names its history table with its schema.
- **ThixNote.Domain** (1.1) is taken as the package; **protected notes** (1.2) are built as described, with the browser code held to the package's fixtures.
- **The import** (1.4, product side): `NoteImportService` (tables `matnote."NoteImport"` and `matnote."LegacyId"`, migration `NoteImports`; the housekeeping forgets
  the old keys after 90 days). The adapter that reads MatCloud's items and calls it is step 3/4.
- **Step 2 and 3 (after the go, 12.12.)**: the API for apps (docs/APP-API.md), live updates and the device name (gap list) are built; the adapter
  `MatNote.CloudModule` against `MatCloud.Modules` 1.2.0 with the move of the old items through `IGeneralSync` (they stay 90 days, then the module's
  housekeeping removes them; nobody reads them meanwhile: the app keeps no collection of the general sync); the packages `MatNote.Web` + `MatNote.CloudModule`
  (workflow `module.yml`, tag `MatNote.Module/v<version>`). German (D1): MatNote.Web's text catalog (English and German, the request's UI culture; MatCloud's adapter sets
  its host's language), module 1.1.0. MatCloud's side is a pull request that waits for ThixNote's client (clients first). Not yet: ThixNote's client (step 5).
- **MatUi's Razor kit** (MatUi 0.18, MatDesign `docs/RAZOR.md`, module 1.2.0): the product and the shell are built from the kit – `<mat-field>` (with its
  kinds picker, tags, colour, date-picker, time-picker), `<mat-buttons>`, `<mat-table>`, `<mat-tabs>`, `_MatToolbar`, `_MatPager`, `_MatFormSummary` and their
  models; MatNote's own controls (`<mn-field>`, `<mn-buttons>`, `<mn-table>`, `<mn-tabs>`, `_NoteToolbar`, `_NotePager`, `_NoteFormSummary`, `ListModels`)
  are deleted, `Product/ToolkitRuleTests` keeps copies out (no type of the kit's names, no tag helper, no partial of lists or forms, no copy of the toolkit's files).
  MatNote.Web takes the package `MatUi` (`$(MatUiVersion)`); the standalone shell links its files from `/_content/MatUi/` (`UiAssets`, no `wwwroot/matui`)
  and fixes the kit's language to its own (`AddMatUiTexts`: English, German with `MATNOTE_LANGUAGE=de`); MatCloud's pages are German, the kit's fallback.
  Not taken 1:1: the delete button's own confirm word (`delete-ok`), the search field as an option (the kit always shows it).
  The adapter (step 3) is built on `MatCloud.Modules` 1.2.0 (`IGeneralSync` for the import, `Stylesheets`/`Scripts` for `_NoteHead`/`_NoteScripts`).
- ThixNote.Domain 1.1.0 (ThixNote dev 99d6cf4) brought `NoteEncryption.IsWellFormed`; MatNote takes it. Outside MatNote: the catalog's name of ThixNote (D8).

## 5. Decisions for the owner

| | Question | Recommended |
| --- | --- | --- |
| D1 | MatNote's pages are English; MatCloud's UI is German. | MatNote gets a text catalog (English and German, as MatDo's) before MatCloud takes the module; the language comes from the host (`de` in MatCloud). |
| D2 | MatNote's types ThixNote cannot edit (rich text, Word, Excel, PDF, files): what does ThixNote do with them? | ThixNote lists them in its library (title, type) and opens them in the browser; it never writes them into the notes folder (a converted copy would lose formatting on the way back). |
| D3 | Notes others share with the person, in ThixNote? | A group "Mit mir geteilt" in the library, from the API, read only or editable as the share says; never files in the notes folder. **Widened 2026-12-15 (section 6):** the desktop also shares (with a person, by link) and sees shared folders. |
| D4 | A link share of a protected note? | Title, lock and (if the share allows exports) the protected file to download; the visitor's browser does not decrypt it. |
| D5 | Attachments on a protected note? | Refused while it is protected (they would not be encrypted). |
| D6 | Which notes can be protected, and what does removing it give? | Markdown and plain text; removing gives Markdown (ThixNote's rule). Rich text cannot be protected. |
| D7 | Can ThixNote also sync with a standalone MatNote (not MatCloud)? | **Decided 2026-12-15: yes, from the start, as MatDo does** – a library on a Server (a standalone MatNote) or in MatCloud, side by side (section 6). |
| D8 | Naming: Matthix.Apps `docs/NAMING.md` says a client of a Mat web app carries the Mat name. | ThixNote becomes "MatNote" for the desktop (repository `MatNoteDesktop`), "Desktop" only under About – a follow-up for the catalog, not part of this work. |
| D9 | MatNote's rich text notes on the desktop (the owner's prompt collection on matnote.schmoldt.it: 91 notes, all rich text, 56 with links, read 2026-12-15) – D2 opens them in the browser only. | **Decided 2026-12-16: convert to Markdown**; Markdown is the default type of a new note (section 6.4). |

## 6. Server or MatCloud, as MatDo (decided 2026-12-15)

The owner wants MatNote to work like MatDo: the desktop app connects either to **a MatNote server** (a standalone MatNote, e.g. matnote.schmoldt.it) or
to **MatCloud**, and sharing works in both. This replaces "MatCloud first, standalone later" (D7).

### 6.1 One API, two hosts

MatNote's API for apps (docs/APP-API.md) already lives in the product (`MatNote.Web`), so both hosts answer the same calls – only the address and the
sign-in differ, as with MatDo (`MatDo.Web` = the API, `src/MatDo` = the device sign-in):

| Host | Address | Sign-in |
| --- | --- | --- |
| MatCloud (module `note`) | `<cloud>/api/v1/note/…` | MatCloud's device sign-in (Konto › Geräte), as today |
| Standalone MatNote | `<server>/api/apps/v1/…` | **new in the shell**: `device/start` + `device/poll` (code in the browser, RFC 8628 in short), the page `/Account/Apps/Link` where the person allows the code, `/Account/Apps` "Connected apps" with *Disconnect*; tokens `mno_…`, only their SHA-256 kept; rate limits as MatDo's. Ported from MatDo's `DeviceSignInApi`, `AppDeviceService`, `Pages/Account/Apps` – the shell's, never the product's (PRODUCT-MODULES.md section 3). |

The shell maps `NoteApi` behind its token guard; the person is the token's `User`. `GET me` gains `server: { name, kind: "matnote" | "matcloud" }` so
the app can show where it is connected.

### 6.2 The desktop app: libraries side by side (Matthix.Apps docs/CONNECTIONS.md)

As MatDo's lists, a person has one or more **libraries** ("Bibliothek"), each in one place, and switches between them in the title bar:

| Kind | What it is |
| --- | --- |
| **Dieser Computer** | the notes folder as today (`.md`, `.txt`, `.txts`), no account; a folder on an NAS works the same way |
| **Server** | a MatNote server; "Server verbinden" → address → sign-in in the browser |
| **MatCloud** | "Mit MatCloud synchronisieren" → sign-in in the browser (or the handover of MatLauncher) |

A Server or MatCloud library keeps its own local folder (one per library, under the app's data folder or a folder the person picks) and syncs it with
the same client (1.3): the code is one `NoteApiClient` with a base address and a token, not a class per host. The old general sync of `note` is only read
once through `legacy-ids` (1.4). The settings call the section **Verbindungen**; *Trennen* removes a library from this computer and leaves the notes on
the server.

### 6.3 Sharing from the desktop

MatNote's rules stay (privacy is the product): a person is named by their exact sign-in name, the app never gets a list of people, a shared note shows
only the sharer's display name. The API gains:

Built as (2026-12-15, module 1.3.0; docs/APP-API.md has the details): `GET shared` gives the shared **folders** as a tree (`parentId` inside what is
shared) and every shared note with the `folderId` of its shared folder; `GET notes/{id}/shares` and `GET folders/{id}/shares`; `POST shares` with `kind`
`person` (the exact sign-in name) or `link` (password, last day, downloads, label); `PUT shares/{id}` changes only what it names; `DELETE shares/{id}`.
One resource for both kinds instead of `shares` + `links`. The rules are one set for the page and the API: `ShareService.SaveAsync`/`StopAsync` (the page
Shares/Edit calls them too). `GET me` names the server (`server: { name, kind }`) and the `features`.

The desktop shows a *Freigeben* dialog (person or link, as the browser's Sharing tab), a group *Mit mir geteilt* (notes and folders, read only or
editable as the share says, opened from the API and never files in the notes folder: D3) and *Von mir geteilt*. A library *Dieser Computer* has no sharing.

### 6.4 Rich text on the desktop (D9, decided 2026-12-16)

What the owner's 91 notes use (read 2026-12-16): lists 75, headings 51, note links 56, bold 6, one table; no italic, underline, strike, colour, code or
quote; 15 without any formatting. All of it has a Markdown form, so **the owner decided: convert to Markdown** (not "read only on the desktop", not a rich
text editor in the desktop app), and **Markdown becomes the default type of a new note** (rich text stays a choice).

- **An action "Convert to Markdown"** for a rich text note and for a folder (with its subfolders), only for the owner, in the note's ribbon and on the folder
  page: the text goes through the export's document model (the same as the `.md` export) into Markdown; a note link becomes `[Title](note:ID)` with the
  same id (Markdown notes know that form: `MarkdownService`); headings, lists, bold and tables keep their form. The note keeps its id, title, folder, tags,
  shares, attachments and history; the rich text before is kept as a version "before the conversion", so it can be put back. What has no Markdown form
  (underline, colours) is said before the conversion, never dropped silently; a folder conversion says how many notes it changed and how many it left.
- **The desktop** then has the converted notes as `.md` files like any other (1.3); D2 stays for what is still rich text, Word, Excel, PDF or a file.
- Later, with the same Markdown: the Drive mirror the owner asked for (notes as `.md` on MatDrive, links as relative paths): planned in [DRIVE.md](DRIVE.md).

In every case the desktop resolves `note:ID` links (open the note, *Linked notes in the text*) and asks for `{{parameters}}` when copying, as the browser.

### 6.5 Steps (replace step 5 of section 3)

5a. **The standalone shell**: device sign-in, `/Account/Apps`, `NoteApi` at `/api/apps/v1` (tests as MatDo's `AppApiTests`). **Built 2026-12-15** (docs/APP-API.md,
    `DeviceSignInTests`); the device tables have no foreign key to `User` and a restore disconnects every app (an old backup must still restore).
5b. **The API**: shares and links, shared folders, `me.server` (product, so both hosts get it; module version up). **Built 2026-12-15** (module 1.3.0,
    `AppApiTests`); MatCloud#9 takes 1.3.0 when it is rebased.
5b2. **Convert to Markdown** (6.4) and Markdown as the default type of a new note: product, module version up. **Built 2026-12-16** (module 1.4.0,
    `MarkdownConversionService`, `MarkdownConversionTests`; a version keeps its type now: `NoteVersion.Type`, migration `VersionType`).
5c. **The desktop client** (ThixNote, later MatNote Desktop): libraries (6.2), `NoteApiClient`, sharing (6.3), rich text as 6.4 decides, note links and
    parameters. Released before MatCloud switches (`Real-TTX/MatCloud#9`).
6. Rollout as before; a Server library works as soon as the standalone MatNote with 5a is live (matnote.schmoldt.it), independent of MatCloud.
