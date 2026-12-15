# MatNote's API for apps

The API ThixNote (MatNote's desktop client) speaks to MatNote (docs/CLOUD-MODULE.md 1.3). The code is `src/MatNote.Web/Api/NoteApi.cs` (the routes) and
`src/MatNote.Web/Services/Apps/NoteAppService.cs` (the rules); tests `tests/MatNote.Tests/Product/AppApiTests.cs`.

## Where it is, and who calls

| Host | Address | Sign-in |
| --- | --- | --- |
| MatCloud (module `note`) | `<cloud>/api/v1/note/…` | MatCloud's device token of the app `note` (Konto › Geräte), the guard `IDeviceRoutes.ForApp` |
| Standalone MatNote | `<server>/api/apps/v1/…` (planned, CLOUD-MODULE.md 6.1) | the shell's device sign-in (`device/start`, `device/poll`, `/Account/Apps`), as MatDo's |

The person is the host's account of the device. Answers are JSON (camelCase, nulls left out). Errors: `{ "error", "message", "field"?, "current"? }` with 404
(not there, or not the person's: the same answer), 409 (changed meanwhile: `current` is the note or folder as it is now), 422 (a field is wrong: `field`).

## Revisions

Every note and folder has a `revision`: the microseconds of its last change, as **text** (larger than a script number holds exactly). A change sends the
revision it saw as `base`; when the record changed since, the answer is 409 with `current`, and the app keeps its own text apart (ThixNote: its conflict copy
"Titel (Konflikt Gerät).md" as a new note). `GET changes` gives the newest revision to ask from next.

## Calls

| Call | What |
| --- | --- |
| `GET me` | `{ api: 1, person: { id, name }, maxUploadMb, types: ["markdown","text","protected"] }`. A MatCloud without MatNote's module answers 404: the app keeps the general sync. |
| `GET changes?since=<revision>` | The person's **own** notes and folders changed after `since` (all without it): `{ revision, more, notes: [note], folders: [folder], deletedNotes: [id], deletedFolders: [id] }`. At most 200 notes a page; `more: true` → ask again from `revision`. Deleted = in the trash (or a folder deleted with its tree). |
| `GET ids` | `{ notes: [id], folders: [id] }` of the person now: what an app has that is not here went away (purged from the trash). |
| `GET notes/{id}` | One note the person may read (their own or shared with them). |
| `POST notes` | `{ title, type: "markdown"\|"text"\|"protected", folderId?, content? \| bytes? }` → 201 note. `bytes`: the `.txts` file (base64), refused when it is no protected note. |
| `PUT notes/{id}` | `{ base, title?, folderId? \| noFolder: true, content? \| bytes? }` → note. A field left out is not changed. `content` only for Markdown and plain text; `content` over a **protected** note → 409 with `error: "protected"` (a plain copy never replaces it); `bytes` only for a protected note. Moving needs the owner. |
| `DELETE notes/{id}?base=` | Into MatNote's trash (the owner). |
| `POST notes/{id}/protect` | `{ base, bytes }`: a Markdown or plain text note becomes protected (the owner; not with attachments). Its text, history and links go on the server. |
| `POST notes/{id}/unprotect` | `{ base, content }`: removing the protection on purpose; the note becomes Markdown. |
| `GET shared` | `{ notes: [{ id, title, type, owner, permission: "read"\|"edit", revision }] }`: notes others share with the person (owner = the display name only). Read and write them with `GET`/`PUT notes/{id}`; they never go into the notes folder (decision D3). |
| `POST folders` | `{ name, parentId? }` → 201 folder. |
| `PUT folders/{id}` | `{ base?, name?, parentId? \| top: true }` → folder (no folder into itself, at most 12 levels). |
| `DELETE folders/{id}` | The folder, its subfolders and their notes into the trash. |
| `GET legacy-ids` | `{ ids: [{ kind: "note"\|"folder", oldKey, newId }] }`: the keys of the general sync of MatCloud's old Note module (a GUID per note, the path per folder) and their new ids, for 90 days after the move: the app renames its index once and sends what it had not sent yet. |

A **note**: `{ id, folderId (own notes only), title, type, content? (markdown, text), bytes? (protected), hash, revision, source?, size, favorite, tags }`.
`type` is one of `markdown`, `text`, `protected`, `richtext`, `docx`, `xlsx`, `pdf`, `file`; an app shows the last five in its list and opens them in the
browser (decision D2). `hash` is ThixNote's content hash (ThixNote.Domain `NoteItems.HashOf`: SHA-256 hex of the UTF-8 text or of the encrypted bytes), so an
app compares without reading. `source` is the device that wrote it last (`ANNA-PC`), none for a browser.
A **folder**: `{ id, parentId?, name, revision }`. Names and titles are free text; the app makes file names of them (ThixNote: `SanitizeTitle`,
`MakeUniquePath`) and keeps which file is which id.

## Live

The browser's list waits on `GET <browser api>/revision?since=&timeout=` (MatCloud: `/live/note/revision`; standalone: `/api/note/revision`) with the cookie: a
number per person that grows with every change of their notes, folders or shares (`NoteSignals`, in memory).
