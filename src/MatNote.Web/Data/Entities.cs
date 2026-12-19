namespace MatNote.Data;

/// <summary>What every record has: an Id (BIGINT) and who created and changed it, and when (the columns are filled by <see cref="NoteDb"/>).</summary>
public abstract class Entity
{
    public long Id { get; set; }

    public DateTime CreateDate { get; set; }

    public long? CreateUserId { get; set; }

    public DateTime UpdateDate { get; set; }

    public long? UpdateUserId { get; set; }
}

/// <summary>A record that supports soft delete: 0 = deleted, 1 = created, 2 = updated. A deleted record is hidden by a query filter (notes stay in the trash).</summary>
public abstract class SoftEntity : Entity
{
    public const short Deleted = 0;
    public const short Created = 1;
    public const short Updated = 2;

    public short UpdateState { get; set; } = Created;
}

public enum NoteType
{
    /// <summary>Rich text: HTML made by the editor, sanitized.</summary>
    RichText = 0,

    PlainText = 1,

    Markdown = 2,

    /// <summary>A Word document (the file is kept as it is).</summary>
    Docx = 3,

    /// <summary>An Excel workbook (the file is kept as it is).</summary>
    Xlsx = 4,

    Pdf = 5,

    /// <summary>Any other file.</summary>
    File = 6,

    /// <summary>
    /// A note protected with a password: its file bytes (<see cref="NoteFile"/>) are a ThixNote <c>.txts</c> file (<c>QNSEC1</c>, PBKDF2-SHA256, AES-256-GCM; ThixNote.Domain).
    /// Only the browser opens and saves it; the server never sees its text (docs/CLOUD-MODULE.md 1.2). The title, folder and tags stay readable.
    /// </summary>
    Protected = 7,
}

public enum SharePermission
{
    Read = 0,
    Edit = 1,
}

public enum ShareKind
{
    /// <summary>With one user of the app.</summary>
    User = 0,

    /// <summary>With anyone who has the link (the anonymous role).</summary>
    Link = 1,
}

/// <summary>
/// A person of the host as MatNote keeps them (table <c>matnote."Person"</c>): the id is the host's account id (never generated here); the sign-in name and the
/// display name are copied from the host when the person acts (<see cref="Services.PeopleService"/>). Every note, folder, tag and share points to its person
/// here, never to the host's accounts (MatDesign docs/PRODUCT-MODULES.md section 2).
/// </summary>
public sealed class Person : Entity
{
    /// <summary>The name the person signs in with at the host (what somebody types to share with them).</summary>
    public string Username { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;
}

public sealed class Folder : SoftEntity
{
    public long OwnerId { get; set; }

    public Person? Owner { get; set; }

    public long? ParentId { get; set; }

    public Folder? Parent { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>A colour the user chose, <c>#rrggbb</c>.</summary>
    public string? Color { get; set; }
}

public sealed class Note : SoftEntity
{
    public long OwnerId { get; set; }

    public Person? Owner { get; set; }

    public long? FolderId { get; set; }

    public Folder? Folder { get; set; }

    public string Title { get; set; } = string.Empty;

    public NoteType Type { get; set; } = NoteType.RichText;

    /// <summary>The HTML of a rich text note, the markdown, or the plain text. Empty for a file.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>The text of the note without markup (or extracted from the file): what the search looks in.</summary>
    public string SearchText { get; set; } = string.Empty;

    public bool IsFavorite { get; set; }

    public string? FileName { get; set; }

    public string? ContentType { get; set; }

    public long FileSize { get; set; }

    /// <summary>Where the note was written last: the name of the device (<c>ANNA-PC</c>) that saved it through the API for apps; null for a browser.</summary>
    public string? UpdateSource { get; set; }

    public List<NoteTag> Tags { get; set; } = [];
}

/// <summary>The bytes of a file note; a table of its own so that a list of notes never loads them.</summary>
public sealed class NoteFile : Entity
{
    public long NoteId { get; set; }

    public Note? Note { get; set; }

    public byte[] Data { get; set; } = [];

    public string Sha256 { get; set; } = string.Empty;
}

public enum VersionKind
{
    /// <summary>Kept by MatNotes before a change replaced it (the first change, a new editor, a new sitting, a long sitting).</summary>
    Auto = 0,

    /// <summary>Saved by a person on purpose, with an optional name.</summary>
    Manual = 1,

    /// <summary>The state that a restore replaced.</summary>
    BeforeRestore = 2,

    /// <summary>The rich text a conversion to Markdown replaced (docs/CLOUD-MODULE.md 6.4): putting it back makes the note rich text again.</summary>
    BeforeConversion = 3,
}

/// <summary>An earlier state of a text note: its title and text as they were, who saved that state and when. Deleted for good together with the note.</summary>
public sealed class NoteVersion : Entity
{
    public long NoteId { get; set; }

    public Note? Note { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    /// <summary>The type of the note in this state; null for a version from before the types were kept (the type the note has now).</summary>
    public NoteType? Type { get; set; }

    public VersionKind Kind { get; set; }

    /// <summary>The name a person gave a version they saved on purpose.</summary>
    public string? Label { get; set; }

    /// <summary>Who saved this state (not who triggered the snapshot).</summary>
    public long? AuthorId { get; set; }

    /// <summary>When this state was saved (the snapshot itself was made later, see <see cref="Entity.CreateDate"/>).</summary>
    public DateTime StateDate { get; set; }

    /// <summary>Length of the text, for the list.</summary>
    public int Size { get; set; }
}

/// <summary>A file attached to a note (of any type: a note can carry any number of them). The bytes are in <see cref="NoteAttachmentFile"/>. Deleted for good, together with its note.</summary>
public sealed class NoteAttachment : Entity
{
    public long NoteId { get; set; }

    public Note? Note { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public long Size { get; set; }
}

/// <summary>The bytes of an attachment; a table of its own so that a list of attachments never loads them.</summary>
public sealed class NoteAttachmentFile : Entity
{
    public long AttachmentId { get; set; }

    public NoteAttachment? Attachment { get; set; }

    public byte[] Data { get; set; } = [];

    public string Sha256 { get; set; } = string.Empty;
}

public sealed class Tag : SoftEntity
{
    public long OwnerId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Color { get; set; }
}

public sealed class NoteTag : Entity
{
    public long NoteId { get; set; }

    public Note? Note { get; set; }

    public long TagId { get; set; }

    public Tag? Tag { get; set; }
}

/// <summary>A note that links to another note (the link is in its content). Kept by the app on every save: it gives the backlinks.</summary>
public sealed class NoteLink : Entity
{
    public long SourceNoteId { get; set; }

    public long TargetNoteId { get; set; }
}

/// <summary>A share of a note or a folder (with everything inside it), with one user or with anyone who has the link.</summary>
public sealed class Share : SoftEntity
{
    /// <summary>The secret in the address of a link share.</summary>
    public Guid Token { get; set; } = Guid.NewGuid();

    public ShareKind Kind { get; set; }

    public long OwnerId { get; set; }

    public long? NoteId { get; set; }

    public Note? Note { get; set; }

    public long? FolderId { get; set; }

    public Folder? Folder { get; set; }

    public long? SharedWithUserId { get; set; }

    public Person? SharedWithUser { get; set; }

    public SharePermission Permission { get; set; }

    /// <summary>A link can have a password (a salted hash).</summary>
    public string? PasswordHash { get; set; }

    public DateTime? ExpiresDate { get; set; }

    /// <summary>Whether a visitor of the link can also download and export.</summary>
    public bool AllowExport { get; set; } = true;

    public string? Label { get; set; }

    public int ViewCount { get; set; }

    public DateTime? LastAccessDate { get; set; }
}


/// <summary>
/// The notes of another store were moved into MatNote for a person once (docs/CLOUD-MODULE.md 1.4: MatCloud's items of the app <c>note</c>): when, and the counts of
/// what was taken and what could not be. One row per person and source makes the move run once.
/// </summary>
public sealed class NoteImport : Entity
{
    public long PersonId { get; set; }

    /// <summary>Where the notes came from (<c>matcloud-note</c>).</summary>
    public string Source { get; set; } = string.Empty;

    public int Notes { get; set; }

    public int Folders { get; set; }

    public int Protected { get; set; }

    /// <summary>Items that could not be taken (no path, neither text nor bytes, bytes that are no protected note).</summary>
    public int Skipped { get; set; }

    /// <summary>Names that were too long and were cut, folders deeper than MatNote allows that were merged into the one above.</summary>
    public int Cut { get; set; }

    /// <summary>When the host removed the old items of the source (MatCloud: 90 days after the move); null while they are kept.</summary>
    public DateTime? SourceRemovedDate { get; set; }
}

/// <summary>The key a moved note or folder had in its old store, and its id in MatNote: a device renames its copy once (<c>GET legacy-ids</c>); kept 90 days.</summary>
public sealed class LegacyId : Entity
{
    public long PersonId { get; set; }

    /// <summary><c>note</c> or <c>folder</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    public string OldKey { get; set; } = string.Empty;

    public long NewId { get; set; }
}

/// <summary>The kind of Drive a person connected (docs/DRIVE.md section 2): both answer the same routes, only the sign-in differs.</summary>
public enum DriveKind
{
    /// <summary>The Drive of an account of a MatCloud (a device token).</summary>
    MatCloud = 0,

    /// <summary>A standalone MatDrive (an app password).</summary>
    MatDrive = 1,

    /// <summary>The Drive of the host MatNote runs in (MatCloud), of the person's own account: no address and no sign-in.</summary>
    Host = 2,
}

/// <summary>Where a connection to a Drive stands.</summary>
public enum DriveState
{
    /// <summary>Signed in; the person has not chosen the notes and the folder yet.</summary>
    Setup = 0,

    /// <summary>The notes are kept as files.</summary>
    Active = 1,

    /// <summary>The person (or a restored backup) paused it.</summary>
    Paused = 2,

    /// <summary>It stopped and waits for a decision of the person (<see cref="DriveConnection.Problem"/> says which).</summary>
    Stopped = 3,

    /// <summary>The Drive does not know the sign-in any more: sign in again.</summary>
    SignedOut = 4,

    /// <summary>The person disconnects and wants the files gone too: they go into the trash of the Drive, then the connection goes.</summary>
    Leaving = 5,
}

/// <summary>What is wrong with a connection: with <see cref="DriveState.Active"/> it is tried again by itself.</summary>
public enum DriveProblem
{
    None = 0,
    Unreachable = 1,
    Full = 2,
    Refused = 3,
    Unexpected = 4,

    /// <summary>The folder on the Drive is gone (deleted, or in the trash).</summary>
    FolderGone = 5,

    /// <summary>The folder of MatNote that was connected is gone.</summary>
    NoteFolderGone = 6,

    /// <summary>Very many files would go at once (<see cref="DriveConnection.ProblemCount"/>): the person says whether that is meant.</summary>
    ManyRemovals = 7,

    /// <summary>A backup was restored: the notes may be older than the files.</summary>
    Restored = 8,

    /// <summary>The folder on the Drive holds more directories than the sync goes through.</summary>
    TooManyDirectories = 9,

    /// <summary>Very many files are gone on the Drive at once: the person says whether their notes go into the trash too, or the files are made again.</summary>
    ManyFilesGone = 10,

    /// <summary>Very many files on the Drive would become notes at once: the person says whether that is meant.</summary>
    ManyFilesNew = 11,
}

/// <summary>The Drive a person connected: their notes are kept there as files (docs/DRIVE.md section 5). One per person.</summary>
public sealed class DriveConnection : Entity
{
    public long PersonId { get; set; }

    public DriveKind Kind { get; set; }

    /// <summary>The address of the MatCloud or MatDrive, without a slash at its end.</summary>
    public string Server { get; set; } = string.Empty;

    /// <summary>The account there, as it is shown (and the user name of the app password).</summary>
    public string Account { get; set; } = string.Empty;

    /// <summary>The token or app password, protected with the host's data protection keys; empty when signed out.</summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>The name this MatNote has as a device there.</summary>
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>The folder on the Drive (its id there) and its path for people (<c>MatNote</c>, <c>Dokumente/MatNote</c>).</summary>
    public long RootItemId { get; set; }

    public string RootPath { get; set; } = string.Empty;

    /// <summary>The folder of MatNote that is connected, null for all notes.</summary>
    public long? FolderId { get; set; }

    /// <summary>What goes in front of the id of a note for its address in this MatNote (<c>https://…/Notes/View?id=</c>): links to notes that are no file.</summary>
    public string NoteAddress { get; set; } = string.Empty;

    public DriveState State { get; set; }

    public DriveProblem Problem { get; set; }

    public int ProblemCount { get; set; }

    /// <summary>The newest change of the person's notes and folders that is on the Drive.</summary>
    public DateTime? SyncedDate { get; set; }

    public DateTime? LastSyncDate { get; set; }

    /// <summary>The next try after a problem.</summary>
    public DateTime? NextTryDate { get; set; }

    public int Failures { get; set; }

    /// <summary>The person asked for a sync now.</summary>
    public bool IsRequested { get; set; }

    /// <summary>The person agreed that many files go (once).</summary>
    public bool AllowRemovals { get; set; }

    /// <summary>The person wants the files MatNote could not read (<see cref="DriveFile.IsChanged"/>) written over (once; the Drive keeps what was there as an earlier version).</summary>
    public bool AllowOverwrite { get; set; }

    /// <summary>The person agreed that the notes of many files that are gone on the Drive go into the trash (once).</summary>
    public bool AllowNoteRemovals { get; set; }

    /// <summary>The person wants the files that are gone on the Drive made again (once).</summary>
    public bool RemakeFiles { get; set; }

    /// <summary>The person agreed that many files become notes (once).</summary>
    public bool AllowArrivals { get; set; }

    /// <summary>Up to where the changes of the Drive were looked at (its feed); empty before the first time.</summary>
    public string Cursor { get; set; } = string.Empty;
}

/// <summary>Which item of the Drive a note or a folder is, and what was written there last.</summary>
public sealed class DriveFile : Entity
{
    public long ConnectionId { get; set; }

    public DriveConnection? Connection { get; set; }

    /// <summary>The note, or null for a folder. No reference: the row stays when the note goes for good, until its file is gone too.</summary>
    public long? NoteId { get; set; }

    public long? FolderId { get; set; }

    public long ItemId { get; set; }

    /// <summary>The name and the directory the item had at the last sync: other ones now were given on the Drive.</summary>
    public string Name { get; set; } = string.Empty;

    public long ParentItemId { get; set; }

    /// <summary>The title of the note (the name of the folder) at the last sync: another one now was given in MatNote.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The SHA-256 of the text of the note (of the bytes of a protected one) at the last sync: another one now was written in MatNote.</summary>
    public string NoteHash { get; set; } = string.Empty;

    /// <summary>The SHA-256 of the file at the last sync: another one now was written on the Drive.</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>
    /// The SHA-256 of what MatNote is about to write: when the connection breaks after the Drive took it and before that is written down here, the next run knows its own
    /// file again and does not take it for a change of somebody. A new file has no <see cref="ItemId"/> yet then (a negative one).
    /// </summary>
    public string PendingSha256 { get; set; } = string.Empty;

    /// <summary>The save of the note that was written (<see cref="Entity.UpdateDate"/> of the note).</summary>
    public DateTime? NoteDate { get; set; }

    /// <summary>The targets of its links when it was written: other ones (a linked note was renamed) write the file again. <c>=</c>: as somebody wrote them on the Drive.</summary>
    public string LinkStamp { get; set; } = string.Empty;

    /// <summary>The file holds a text anybody can read: it goes for good when the note gets a password.</summary>
    public bool IsReadable { get; set; }

    /// <summary>The file was changed on the Drive into something that is no text for a note (not UTF-8, too long): it is left alone.</summary>
    public bool IsChanged { get; set; }

    /// <summary>The note and its file are both in the trash: when one comes back, the other does.</summary>
    public bool IsGone { get; set; }
}
