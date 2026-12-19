# Notes as `.md` files on the Drive, with links that work

**A plan of 2026-12-18, accepted by the owner the same day (section 8). Steps 1 to 5 are built (section 9).** The wish (2026-12-15): the notes are also `.md` files on the Drive, and one can
link them "as now". docs/CLOUD-MODULE.md 6.4 left it for later ("the Drive mirror").

## 1. The idea

A person connects MatNote to **a folder of their Drive**. MatNote keeps their notes there as plain files and takes changes of these files back:

```
Drive › MatNote
├─ Prompts
│  ├─ Code review.md            [Tone](Building%20blocks/Tone.md)
│  └─ Building blocks
│     └─ Tone.md                [Code review](../Code%20review.md)
└─ Ideas.txt
```

- **MatNote stays the store**, the Drive has the files. Sharing, history, `[[`, backlinks, `{{parameters}}` and the desktop app stay as they are.
- **In MatNote a link is an id** (`[Tone](note:42)`), **in the file it is a relative path.** MatNote translates in both directions. So a link works in VS Code,
  Obsidian or on GitHub, and renaming or moving a note never breaks one: MatNote writes the new path into every file that links to it.
- The files are plain: no header, no ids, no marker (which file is which note is kept in MatNote).

### Why not another way

| Way | Why not |
| --- | --- |
| The files on the Drive are the only store, MatNote is an editor for them | Sharing, history, tags, protected notes, backlinks and the API of the desktop app all hang on MatNote's tables; they would be built a second time on files. A link by path breaks when somebody renames a file while MatNote is not looking. |
| The notes folder of MatNote Desktop inside the synced folder of MatDrive Desktop (possible today without any work) | The links stay `note:42`, which no other program knows; it runs only while that computer is on; two syncs work on the same files, so a second computer makes conflict copies. Not recommended. |
| An export to the Drive, one way | It is step 2 of this plan. A change in the file would be lost with the next export, so it is not the end. |

## 2. What was found (read 2026-12-18)

- **One Drive API for both hosts.** MatCloud (`<cloud>/api/v1/drive`) and a standalone MatDrive (`<server>/api/v1/drive`) answer the same routes: items with ids that
  survive renaming and moving, `If-Match` with an ETag, SHA-256, the trash, and a feed of changes (`changes`, `changes/wait`). Everything the sync needs is there.
  Only the sign-in differs: MatCloud's device token, MatDrive's app password from its own device sign-in.
- **MatNote as MatCloud's module cannot use MatCloud's `ICloudFiles` for this**: it serves the person in the browser only and has no folders, no moving and no changes.
- **Who may call the Drive in MatCloud:** MatDrive's own devices and the guests (`GuestApps`: write, calc, show, sync, pdf). `note` is none of them.
- **The owner's notes** are on matnote.schmoldt.it (standalone): 93 notes, **92 still rich text** and 1 Markdown, 219 links, 2 folders, no attachments, 2 cases of
  the same title twice in one folder. On matcloud.info there are 5 notes.
- **Every save through the Drive's API is a version** (`coalesce: null`); only the editors and WebDAV merge saves. MatNote saves while typing. Merging is no way out: the
  ETag of the API is the id of the version, so a merged save would change a file under an ETag that still looks current. MatNote waits instead (section 5).
- **MatDrive shows a `.md` file as its source text**: a link in it cannot be clicked there.

## 3. What becomes which file

| In MatNote | On the Drive | Back |
| --- | --- | --- |
| Markdown | `Title.md`, links as relative paths | yes |
| Plain text | `Title.txt`, links in the same form | yes |
| Protected | `Title.txts`, the encrypted bytes as they are | yes, when the bytes are a protected note (`NoteEncryption.IsWellFormed`) |
| Rich text | nothing until it is converted (decision E3): connecting says how many there are and offers *Convert to Markdown* | – |
| Word, Excel, PDF, other files | nothing in the first version | – |
| Folders | directories, empty ones too | yes |
| Attachments | nothing in the first version; later `Title - attachments/`, as the folder export names them | – |
| Tags, favourites, colours, history, shares | stay in MatNote | – |
| Notes others share with the person | never: they are not the person's (as D3) | – |

**Names**: `FileNames.Safe` and `UniquePath`, as the export; compared without case. Two notes of one title in one folder are `Title.md` and `Title (2).md`; the number is
only in the file name, the title in MatNote stays. A file that is renamed on the Drive renames the note.

## 4. Links

**Out (MatNote → file).** `[Title](note:42)` becomes `[Title](<path from the folder of this file>)`: forward slashes, every part percent-encoded (space, `(`, `)`, `#`, `?`,
`%`), so every Markdown program reads it. A target without a file (a rich text or Word note, a note outside the connected folder, a note of somebody else) gets
its address in MatNote (`https://matnote…/Notes/View?id=42`). The text of the link is never changed. Code blocks and inline code are left alone, and so are links by reference (`[a][1]`).

**In (file → MatNote).** A relative link is resolved from the folder of the file; when it hits a connected file it becomes `note:ID`, an address of this MatNote does
too. Anything else (a web address, a picture, a place inside a file like `Tone.md#examples`, a path that leads nowhere) stays exactly as it was written. A path that leads nowhere is tried again when a new
file arrives, so a set of files may come in any order.

**A note is renamed or moved**: its file too, then every file whose text now reads differently is written again (`NoteLink` knows who links to it; a moved folder also
changes the links across its border). **Round trip is a rule with a test**: a text whose links name notes
by id comes back exactly. A path somebody typed by hand may be spelled another way than MatNote's (`./Tone.md`); the sync must not rewrite a file only for that,
or the editor that has it open would complain (step 3).

Later (step 6): `[[Title]]` in a file (Obsidian's form) becomes a link when exactly one note has that title.

## 5. The sync

In `MatNote.Web`, so both hosts get it:

- **`DriveConnection`** (person, kind MatCloud or MatDrive, address, account, the token protected with Data Protection, the Drive folder, the MatNote folder or all
  notes, cursor, state, last error) and **`DriveFile`** (note or folder ↔ item id of the Drive, ETag, SHA-256 and the revision of both sides at the last sync).
- **`IDriveClient`**: the folder operations the sync needs. `HttpDriveClient` speaks the API of section 2; MatCloud's module gets an implementation inside the process
  (step 5). One engine, two clients.
- **`DriveSync`**, one run per connection at a time: changes of the Drive first (step 3), then the own ones: after 60 s without a save, at the latest 10 minutes after the
  first, so typing does not fill the versions. Equal SHA-256 = nothing to do, so nothing runs in circles. Changes from the Drive go through `NoteService` like a save in the
  browser: access, history (`UpdateSource` = "Drive") and live lists work as always.

Rules, in this order of importance:

1. **No text is ever lost.** Both sides changed since the last sync: the note keeps MatNote's text, the text of the file becomes a new note "Title (Konflikt Drive)" (the
   form of the desktop app). Writing always names the ETag; a 412 is treated as a change of the Drive.
2. **Deleting means the trash, on both sides.** A file in the Drive's trash (or moved out of the folder) puts the note into MatNote's, and back again when it is restored;
   the same the other way round. Writing is stronger than deleting: a note somebody wrote in since the last sync stays, and its file is made again.
3. **A brake.** When more than 20 notes or files, or more than half of them (and at least 5), would go at once, when more than 100 files would become notes at once, or when
   the connected folder itself is gone, the sync stops and asks.
4. **Protecting a note removes its readable file for good**, with all its versions on the Drive (trash, then delete): else the plain text would stay there. The page says
   that backups made before and copies on synced computers may still hold it.
5. **The first connection** to a folder with files in it: an equal file is linked to its note, a different one of the same name is kept as a second note, the others become
   new notes. Nothing is overwritten.
6. **After a restore of a backup** the connection is paused; the person starts it again, and it compares everything (rule 1 for what differs).
7. **Disconnecting** leaves the files on the Drive (a choice: into the trash) and removes the token.
8. The Drive is full, unreachable or signed out: the notes work as always, the connection says so and tries again (1, 5, 15, 60 minutes).
9. The log has ids and counts, never a title, a path, a text or a token.

**Privacy.** The text of the notes lies on the Drive as readable files, except protected notes. If the chosen folder is shared on the Drive, these people see the notes:
connecting says so (MatNote cannot see whether it is shared: the Drive tells that only to its own devices). Only the person's own Drive can be chosen.

## 6. What the person sees

- **Account › Connections** (Matthix.Apps docs/CONNECTIONS.md: "Verbindungen", "Trennen"): *Connect a Drive* → MatCloud or a MatDrive address → sign-in in the browser with
  a code → which notes (all, or one folder) → which Drive folder (`MatNote` proposed) → what will happen, in numbers: files to make, rich text notes to convert, notes
  that stay out. Then: account, folder, last sync, *Sync now*, *Pause*, *Disconnect*. In MatCloud there is no sign-in: the Drive of the account is there.
- **At a note**: *Open on the Drive* in its menu.
- **On the Drive** (step 4): MatDrive shows a `.md` file rendered, a relative link opens the file it names; the source stays one click away. This serves every `.md`
  file, not only MatNote's. In MatCloud a connected file also offers *Öffnen in MatNote* (`FileHandler` `note.markdown`).

## 7. Steps

Each step lands on `dev` with green CI; `main` and every rollout stay the owner's decision.

| | What | Where | Good for |
| --- | --- | --- | --- |
| 1 | **Links and paths**: the tree of files from notes and folders, links out and in, the round trip test. No network. | MatNote.Web | The folder export (zip) already gets `.md` files with working links. |
| 2 | **MatNote → Drive**: the connection with its page, the sign-in, `HttpDriveClient`, the worker, writing, renaming, deleting. MatCloud: app id `matnote` "MatNote (Server)" (as `matbill`, `matpaper`) as a guest of the Drive. | MatNote, MatCloud contract, MatDrive | The collection lies on the Drive as `.md` with links. Until step 3 the page says that changes in the files are not taken back; a changed file is kept, never overwritten. |
| 3 | **Drive → MatNote**: the feed, conflicts, the brake, restored files. | MatNote.Web | Notes can be edited in any program. |
| 4 | **MatDrive renders `.md`** with relative links, in the Drive and in link shares (sanitized, no pictures from outside). | MatDrive.Web | Links can be clicked on the Drive itself. |
| 5 | **MatCloud's module**: folders, moving and changes for modules in `MatCloud.Modules` 1.7 (additive), offered by the Drive, used by MatNote's adapter; *Öffnen in MatNote*. | MatCloud, MatDrive, MatNote adapter | The same without a sign-in, for notes in MatCloud. |
| 6 | Later, each on its own: attachments, Word/PDF notes as files, `[[Title]]`, MatNote Desktop refusing a library folder inside a MatDrive folder. | | |

**Tests**: the round trip over every form of link (also with generated titles: umlauts, brackets, `%`, `#`, same titles); the sync against a Drive in memory (two sides
changing, 412, the brake, protecting, a full Drive); end to end a throwaway MatNote against a throwaway MatDrive and a throwaway MatCloud on ve-docker-2.
**Before the rollout on matnote.schmoldt.it**: a backup, then the conversion of the rich text notes, then the connection.

## 8. Decisions for the owner

| | Question | Recommended |
| --- | --- | --- |
| E1 | One way (MatNote → Drive) or both? | Both, in two steps (2, then 3). **Accepted.** |
| E2 | Which Drive gets the notes of matnote.schmoldt.it: matcloud.info or drive.rltx.de? | matcloud.info. The code is the same for both, so this is needed only when step 2 is rolled out. **Open.** |
| E3 | Rich text notes (92 of 93 on matnote.schmoldt.it)? | Convert them to Markdown when connecting; the rich text stays in the history and can be put back. Those that are not converted get no file. **Accepted.** |
| E4 | All notes or one folder? | The person chooses when connecting; all notes are proposed. **Accepted.** |
| E5 | Tags and favourites in the file (a YAML header)? | No: plain files. Can be added later as a switch. **Accepted.** |

## 9. Where it stands

**Step 1 (2026-12-18, module 1.6.0):**

- `Services/Export/NoteFileTree`: folders and notes → the path of each file (safe names, a number for a taken one, two folders of one safe name are two directories);
  `Services/Export/NoteFileLinks`: `ToFile` and `ToNote` (Markdown through the parser that shows the note, plain text, rich text as `.html`), `Relative`, `Resolve`. Both pure.
  `addressOf` / `noteOfAddress` (the address of a note without a file) are there for step 2; the exports do not use them.
- **The MatNotes archive** links its files by path; the import resolves them. An archive of before (links by id) still comes back. An older MatNote that imports a
  new archive gets the notes, but their links stay paths.
- **The readable export** of a folder links the files in Markdown and web pages when *Copy linked notes into the notes* is off.
- **The import of any zip** whose files link to each other by path makes notes that link to each other.
- Tests: `Export/NoteFileLinksTests` (also 4,800 texts made by chance, out and back), `Product/LinkedFilesTests` (import, copy of a folder, old archive; PostgreSQL).
- For step 2: the tree numbers names in the order it gets the notes; a file that exists on the Drive has to keep its name (`DriveFile`).

**Step 2 (2026-12-18, module 1.7.0; MatCloud contract 1.38.0, MatDrive.Module 1.7.0):**

- `Services/Drive/`: `IDriveClient` / `HttpDriveClient` (the API of section 2; nothing of an unexpected answer is shown or logged, no redirect is followed, link-local addresses
  are never called), `DriveSignIns` (the sign-in with a code at a MatDrive or a MatCloud, running ones in memory), `DriveConnectionService` (what the page does; the secret
  protected with Data Protection), `DriveSync` (the run), `DriveSyncWorker` (when: every 15 s a look, asked for = at once, problems after 1, 5, 15, 60 minutes).
- Tables `matnote."DriveConnection"` and `"DriveFile"`, migration `DriveConnections` by hand with IF NOT EXISTS and without a reference to `Person` (a backup from before must restore).
- **A run compares what should be there with what is there** and writes every step down at once. So a run that was cut off goes on, one without a change does nothing, and names
  and places on the Drive follow MatNote (a file that was moved or renamed there is put back, one that was deleted is made again – until step 3 takes such changes back).
  Two names that change places go through `~matnote-<id>`. A numbered name stays (`Plan (2).md`), also when `Plan.md` goes.
- **A file whose text was changed on the Drive** is kept and named on the page; the person can write their notes over it (the Drive keeps the text as a version).
- The page `/Connections` (a tab of the account in the standalone shell, `NoteAddresses.AccountTabs`); only where the host sets `NoteAddresses.DriveConnections`. In MatCloud it does not exist
  until step 5. The conversion of the rich text notes runs before the first sync.
- A restore pauses every connection (`DriveConnectionService.PauseAllAsync`); deleting an account ends it and leaves the files.
- Tests: `Product/DriveSyncTests` (a Drive in memory, `FakeDrive`; also changes by chance on a connection that breaks before or after a call did its work) and, by hand against
  throwaway servers, `tests/e2e/drive.mjs` (a real MatDrive or MatCloud, in the browser).
- For step 3: `DriveFile` already has both sides of the last sync (SHA-256, the save of the note); a moved or renamed item is seen in `DriveSync.LookAsync`.

**Step 3 (2026-12-19, module 1.8.0):** `Services/Drive/DriveSync.Incoming.cs`, before the writing part in every round.

- **Each side is compared with the last sync, not with the other side** (`DriveFile`: name, directory, SHA-256 of the file; title, hash of the text). Only one changed: it goes over.
  Both changed: the name and the place are MatNote's; of two texts both stay (rule 1).
- **What becomes a note**: `.md`, `.txt`, `.txts` in the folder and below it. Not: hidden names (`.obsidian`, `~$…`), other files, what is no UTF-8 text or too long – MatNote could not give
  it back as it was. When a connected file turns into such a thing it is left alone and named on the page. A new directory becomes a folder when it is empty or holds notes;
  one with pictures only does not.
- **A file stays as it was written** (line ends, `./Tone.md`) until the note changes or a link in it has to follow a note. Links that lead nowhere are tried again when files arrive,
  and those of a file that was moved and written in one go are read from where it was.
- **An own write is known again**: `DriveFile.PendingSha256` is kept before a file is written. Without it, a connection that broke right after the Drive took the file made MatNote take its
  own file for somebody's change.
- **When**: `DriveSyncWorker.WatchAsync` waits at the Drive's feed (`changes/wait`) and asks for a run when a change concerns the notes, 5 s after the last one; own writes do not. The
  cursor is kept. Everything is compared every 6 hours anyway.
- What comes from the Drive is saved as the person's change (`ActingPerson`, "device" Drive), so the history, the backlinks and the live list work.
- **A restored backup**: what is newer on the Drive comes back.
- Migration `DriveBothWays` (by hand, IF NOT EXISTS); rows of step 2 get their values at the next run.
- Tests: `Product/DriveIncomingTests`; its last one changes both sides by chance on a breaking connection (`MATNOTE_TEST_SEEDS=5-64` for more after a change of the sync) and checks that both
  end up the same and no text is lost.

**Step 4 (2026-12-19, MatDrive.Module 1.8.0, in MatDrive):** `Services/Files/MarkdownView`. A `.md` file up to 1 MB is a page in the preview of the explorer, at `/drive/view/{id}` and behind a shared
link; its source is one click away. A relative link opens the file it names (in the preview without leaving the folder, with a way back), one to a heading goes there, pictures of the Drive are
shown. HTML in the file is text, nothing is loaded from another server, and a link to something the reader may not open is plain text. Storage locations show the text as before.

**Step 5 (2026-12-19, module 1.9.0; MatCloud.Modules 1.7.0, MatDrive.Module 1.9.0):**

- **The contract**: `ICloudDrives.OpenAsync(account, app)` gives a module the own drive of an account (`ICloudDrive`), also without the person in the browser. The Drive names the modules it lets
  in (`DriveApps`: `note`); MatCloud asks the switches of both apps and the account, and weighs what is written against the space of the plan. The devices of `note` get nothing by it.
- **In MatDrive**: `NeighbourDrive`, the API for apps without HTTP (the same business layer). What a sync reads and writes is not in "Recent" (`Saves.IsSync`), also for a MatNote server.
- **In MatNote**: the kind `DriveKind.Host` (no address, no token), `NoteAddresses.HostDrive` and `DriveFolder`; `CloudDriveClient` in the adapter, a scope for every call. The sync is the
  one of steps 2 and 3. The page is *Verbindungen* in MatNote's menu and starts with the choice of the notes and the folder.
- **The folder proposed is `Notizen`**, not `MatNote`: that is the one a MatNote server of the same person takes. Two MatNotes must not share a folder: each would take the files of the other for
  its notes.
- ***In MatNote öffnen*** at every `.md` and `.txts` of the Drive (`FileHandler` `note.markdown`, rank 0: the click still shows the file): a file that is a note opens the note, another one can
  be copied into the notes. ***Auf dem Drive öffnen*** at a note that is a file, for every kind of Drive.
- **Found by its test**: what somebody wrote on the Drive between the first sync and the first look at the feed waited for up to 6 hours. The first look counts now.
- Tests: `NoteModuleTests.The_notes_are_files_on_the_Drive_of_the_account`, MatDrive's `NeighbourDriveTests`, MatCloud's `CloudDrivesTests`; by hand `tests/e2e/cloud-drive.mjs` against a throwaway MatCloud.
