# MatNote's API for apps

The API ThixNote (MatNote's desktop client) speaks to MatNote (docs/CLOUD-MODULE.md 1.3). The code is `src/MatNote.Web/Api/NoteApi.cs` (the routes) and
`src/MatNote.Web/Services/Apps/NoteAppService.cs` (the rules); tests `tests/MatNote.Tests/Product/AppApiTests.cs`.

## Where it is, and who calls

| Host | Address | Sign-in |
| --- | --- | --- |
| MatCloud (module `note`) | `<cloud>/api/v1/note/…` | MatCloud's device token of the app `note` (Konto › Geräte), the guard `IDeviceRoutes.ForApp` |
| Standalone MatNote | `<server>/api/apps/v1/…` | the shell's device sign-in, as MatDo's (below) |

### Sign-in at a standalone MatNote

Each device signs in in the browser – nobody copies a key (the same steps as MatDo's and MatCloud's; `src/MatNote/Platform/AppsApi.cs`):

1. `POST device/start` (no token) `{ "client": "matnote-desktop", "deviceName": "ANNA-PC" }` → `{ "deviceCode", "userCode": "WXYZ-1234",
   "verificationUrl": "<server>/Account/Apps/Link?code=WXYZ-1234", "interval": 3, "expiresIn": 600 }`. A MatNote without it answers 404 (or, before its setup,
   a redirect): the app says the server needs an update.
2. The app shows `userCode` and opens `verificationUrl`. The person signs in as always (with two-step verification), compares the code and allows or denies
   the device for their own account – any person, not only administrators.
3. Meanwhile the app polls `POST device/poll` `{ "deviceCode" }` every `interval` seconds: `428 { "error": "authorization_pending" }` while waiting,
   `200 { "token": "mno_…", "accountName": "Anna" }` exactly once, `400 { "error": "access_denied" }` when denied, `400 { "error": "expired_token" }` when
   expired, unknown, fetched already or the account was switched off. Start and poll: 30 a minute per address; every other call 600 a minute per token; over
   it `429 { "error": "rate_limited" }`.

Every call then carries `Authorization: Bearer mno_…`. The device appears under Account › Connected apps (`/Account/Apps`: app, device, connected, last used,
*Disconnect*). Signing in the same client and device name again replaces its old token; MatNote keeps only a SHA-256 of it. A disconnected device, a switched-off
or deleted account, and every restore of a backup answer **401** `{ "error": "unauthorized" }` – the app signs the library out and offers to sign in again.
A new password does not disconnect the apps; *Disconnect* does.

The person is the host's account of the device. Answers are JSON (camelCase, nulls left out). Errors: `{ "error", "message", "field"?, "current"? }` with 404
(not there, or not the person's: the same answer), 409 (changed meanwhile: `current` is the note or folder as it is now), 422 (a field is wrong: `field`).

## Revisions

Every note and folder has a `revision`: the microseconds of its last change, as **text** (larger than a script number holds exactly). A change sends the
revision it saw as `base`; when the record changed since, the answer is 409 with `current`, and the app keeps its own text apart (ThixNote: its conflict copy
"Titel (Konflikt Gerät).md" as a new note). `GET changes` gives the newest revision to ask from next.

## Calls

| Call | What |
| --- | --- |
| `GET me` | `{ api: 1, person: { id, name }, server: { name, kind: "matnote"\|"matcloud" }, maxUploadMb, types: ["markdown","text","protected"], features: ["shares","links","sharedFolders","myShares"] }`. `server.name` is the host of the public address (else of the request). A MatCloud without MatNote's module answers 404: the app keeps the general sync. An older MatNote has no `features`: the app hides sharing; one without `myShares` has no `GET shares`. |
| `GET changes?since=<revision>` | The person's **own** notes and folders changed after `since` (all without it): `{ revision, more, notes: [note], folders: [folder], deletedNotes: [id], deletedFolders: [id] }`. At most 200 notes a page; `more: true` → ask again from `revision`. Deleted = in the trash (or a folder deleted with its tree). |
| `GET ids` | `{ notes: [id], folders: [id] }` of the person now: what an app has that is not here went away (purged from the trash). |
| `GET notes/{id}` | One note the person may read (their own or shared with them). |
| `POST notes` | `{ title, type: "markdown"\|"text"\|"protected", folderId?, content? \| bytes? }` → 201 note. `bytes`: the `.txts` file (base64), refused when it is no protected note. |
| `PUT notes/{id}` | `{ base, title?, folderId? \| noFolder: true, content? \| bytes? }` → note. A field left out is not changed. `content` only for Markdown and plain text; `content` over a **protected** note → 409 with `error: "protected"` (a plain copy never replaces it); `bytes` only for a protected note. Moving needs the owner. |
| `DELETE notes/{id}?base=` | Into MatNote's trash (the owner). |
| `POST notes/{id}/protect` | `{ base, bytes }`: a Markdown or plain text note becomes protected (the owner; not with attachments). Its text, history and links go on the server. |
| `POST notes/{id}/unprotect` | `{ base, content }`: removing the protection on purpose; the note becomes Markdown. |
| `GET shared` | `{ folders: [{ id, parentId?, name, owner, permission }], notes: [{ id, folderId?, title, type, owner, permission: "read"\|"edit", revision }] }`: what others share with the person (owner = the display name only). A shared folder comes with its subfolders (`parentId` only inside what is shared); a note in one of them names it in `folderId`, a note shared alone has none. Read and write the notes with `GET`/`PUT notes/{id}`; they never go into the notes folder (decision D3). |
| `GET notes/{id}/shares`, `GET folders/{id}/shares` | `{ shares: [share] }` of the person's own note or folder (404 for anything else). |
| `GET shares` | `{ shares: [share] }`: every share of the person's own notes and folders, newest first, each with `title` (the note's title or the folder's name) – "Von mir geteilt" of an app. A share of a note or folder in the trash is left out. |
| `POST shares` | `{ noteId \| folderId, kind: "person"\|"link", userName?, permission?: "read"\|"edit", until?, password?, allowDownload?, label? }` → 201 share. `person` needs the **exact** sign-in name (`userName`): an unknown one is 422 `userName` – MatNote never lists people. The same person again changes their share. `until` = the last day (`yyyy-MM-dd`, the server's zone). A link: `password` (4 characters at least), `allowDownload` (default true), `label` for the owner. Errors: 422 with `field` `userName`, `until`, `password`, `kind` or `noteId`. |
| `PUT shares/{id}` | `{ permission?, until?, password?, removePassword?, allowDownload?, label? }` → share. Only what is in the body changes; `until: ""` = no end. The kind and the person stay. |
| `DELETE shares/{id}` | Stops the share → 204 (404 when it is not the person's). |
| `POST folders` | `{ name, parentId? }` → 201 folder. |
| `PUT folders/{id}` | `{ base?, name?, parentId? \| top: true }` → folder (no folder into itself, at most 12 levels). |
| `DELETE folders/{id}` | The folder, its subfolders and their notes into the trash. |
| `GET legacy-ids` | `{ ids: [{ kind: "note"\|"folder", oldKey, newId }] }`: the keys of the general sync of MatCloud's old Note module (a GUID per note, the path per folder) and their new ids, for 90 days after the move: the app renames its index once and sends what it had not sent yet. |

A **note**: `{ id, folderId (own notes only), title, type, content? (markdown, text), bytes? (protected), hash, revision, source?, size, favorite, tags }`.
`type` is one of `markdown`, `text`, `protected`, `richtext`, `docx`, `xlsx`, `pdf`, `file`; an app shows the last five in its list and opens them in the
browser (decision D2). `hash` is ThixNote's content hash (ThixNote.Domain `NoteItems.HashOf`: SHA-256 hex of the UTF-8 text or of the encrypted bytes), so an
app compares without reading. `source` is the device that wrote it last (`ANNA-PC`), none for a browser.
A **share**: `{ id, kind: "person"|"link", noteId? | folderId?, userName?, name? (person: the sign-in name the owner typed, the display name), permission,
until?, hasPassword, allowDownload, label?, url? (link), views }`. The rules are the page's (`ShareService`): only the owner shares, a person is named, never chosen.
A **folder**: `{ id, parentId?, name, revision }`. Names and titles are free text; the app makes file names of them (ThixNote: `SanitizeTitle`,
`MakeUniquePath`) and keeps which file is which id.

## Live

The browser's list waits on `GET <browser api>/revision?since=&timeout=` (MatCloud: `/live/note/revision`; standalone: `/api/note/revision`) with the cookie: a
number per person that grows with every change of their notes, folders or shares (`NoteSignals`, in memory).
