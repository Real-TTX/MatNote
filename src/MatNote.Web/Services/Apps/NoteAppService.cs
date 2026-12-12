using System.Text;
using MatNote.Data;
using Microsoft.EntityFrameworkCore;
using ThixNote.Domain;

namespace MatNote.Services.Apps;

/// <summary>A note as the API for apps gives it (docs/APP-API.md). <see cref="Content"/> only for Markdown and plain text, <see cref="Bytes"/> only for a protected note.</summary>
public sealed record AppNote(
    long Id, long? FolderId, string Title, string Type, string? Content, string? Bytes, string Hash, string Revision, string? Source, long Size, bool Favorite, IReadOnlyList<string> Tags);

/// <summary>A folder of the person.</summary>
public sealed record AppFolder(long Id, long? ParentId, string Name, string Revision);

/// <summary>What changed since a revision: the person's own notes and folders, those that went into the trash or away, and the revision to ask from next.</summary>
public sealed record AppChanges(string Revision, bool More, IReadOnlyList<AppNote> Notes, IReadOnlyList<AppFolder> Folders, IReadOnlyList<long> DeletedNotes, IReadOnlyList<long> DeletedFolders);

/// <summary>A note somebody shared with the person: who (the display name, nothing else) and what they may do.</summary>
public sealed record AppSharedNote(long Id, string Title, string Type, string Owner, string Permission, string Revision);

/// <summary>What an app sends to make or change a note. A field that is missing is not changed.</summary>
public sealed record AppNoteInput(string? Title, string? Type, long? FolderId, bool? NoFolder, string? Content, string? Bytes, string? Base);

/// <summary>What an app sends to make or change a folder.</summary>
public sealed record AppFolderInput(string? Name, long? ParentId, bool? Top, string? Base);

/// <summary>The answer of a change: the note or folder, or why not – <see cref="Status"/> 404 (not found or not allowed), 409 (changed meanwhile: <see cref="Current"/> is it now), 422 (with the field).</summary>
public sealed record AppResult<T>(T? Value, int Status = 200, string? Error = null, string? Message = null, string? Field = null, object? Current = null)
{
    public static AppResult<T> Ok(T value, int status = 200) => new(value, status);

    public static AppResult<T> NotFound() => new(default, 404, "not_found", "This note or folder does not exist.");

    public static AppResult<T> Invalid(string field, string message) => new(default, 422, "invalid", message, field);

    public static AppResult<T> Conflict(object current, string message, string error = "conflict") => new(default, 409, error, message, Current: current);
}

/// <summary>
/// The API for apps (ThixNote, docs/APP-API.md, docs/CLOUD-MODULE.md 1.3), the business side: the person's own notes and folders as a change feed and changes to
/// them, the notes shared with the person, protect and remove the protection, the old keys of moved notes. Every change carries the revision of the state the app
/// saw (<c>base</c>): a newer save elsewhere answers 409 with the note as it is now, so the app keeps its own text as a conflict copy. A plain text never replaces
/// a protected note. The person comes from the host (a device of the API, through <see cref="CurrentPerson"/>).
/// </summary>
public sealed class NoteAppService(NoteDb db, CurrentPerson me, AccessService access, NoteService notes, ProtectedNotes protectedNotes, FolderService folders, NoteImportService imports)
{
    /// <summary>The most notes a page of the change feed carries.</summary>
    public const int PageSize = 200;

    public static string TypeName(NoteType type) => type switch
    {
        NoteType.Markdown => "markdown",
        NoteType.PlainText => "text",
        NoteType.Protected => "protected",
        NoteType.RichText => "richtext",
        NoteType.Docx => "docx",
        NoteType.Xlsx => "xlsx",
        NoteType.Pdf => "pdf",
        _ => "file",
    };

    /// <summary>The revision of a record: the microseconds of its last change, as text (more than a script number holds exactly).</summary>
    public static string RevisionOf(DateTime updateDate) => (updateDate.Ticks / 10).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public async Task<AppChanges> ChangesAsync(string? since, CancellationToken ct = default)
    {
        var id = me.RequiredId;
        var from = ParseRevision(since);
        var changed = await db.Notes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.OwnerId == id && n.UpdateDate > from)
            .OrderBy(n => n.UpdateDate).ThenBy(n => n.Id)
            .Take(PageSize + 1)
            .ToListAsync(ct);
        var more = changed.Count > PageSize;
        if (more)
        {
            changed.RemoveAt(PageSize);

            // the next page starts after the last revision of this one: notes of the same moment never fall between two pages
            var lastDate = changed[^1].UpdateDate;
            if (changed.Any(n => n.UpdateDate < lastDate))
            {
                changed.RemoveAll(n => n.UpdateDate == lastDate);
            }
            else
            {
                changed = await db.Notes.IgnoreQueryFilters().AsNoTracking().Where(n => n.OwnerId == id && n.UpdateDate == lastDate).OrderBy(n => n.Id).ToListAsync(ct);
            }
        }

        var until = changed.Count > 0 && more ? changed[^1].UpdateDate : (DateTime?)null;
        var changedFolders = await db.Folders.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.OwnerId == id && f.UpdateDate > from && (until == null || f.UpdateDate <= until))
            .OrderBy(f => f.UpdateDate).ToListAsync(ct);
        var live = changed.Where(n => n.UpdateState != SoftEntity.Deleted).ToList();
        var records = await RecordsAsync(live, ct);
        var last = new[] { changed.Select(n => n.UpdateDate).DefaultIfEmpty().Max(), changedFolders.Select(f => f.UpdateDate).DefaultIfEmpty().Max() }.Max();
        return new AppChanges(
            last > from ? RevisionOf(last) : RevisionOf(from),
            more,
            records,
            changedFolders.Where(f => f.UpdateState != SoftEntity.Deleted).Select(Folder).ToList(),
            changed.Where(n => n.UpdateState == SoftEntity.Deleted).Select(n => n.Id).ToList(),
            changedFolders.Where(f => f.UpdateState == SoftEntity.Deleted).Select(f => f.Id).ToList());
    }

    /// <summary>Every id of the person's own notes and folders now: what an app no longer finds here went away (a purge, a lost share).</summary>
    public async Task<(IReadOnlyList<long> Notes, IReadOnlyList<long> Folders)> IdsAsync(CancellationToken ct = default)
    {
        var id = me.RequiredId;
        return (await db.Notes.AsNoTracking().Where(n => n.OwnerId == id).Select(n => n.Id).ToListAsync(ct),
            await db.Folders.AsNoTracking().Where(f => f.OwnerId == id).Select(f => f.Id).ToListAsync(ct));
    }

    public async Task<AppResult<AppNote>> GetAsync(long noteId, CancellationToken ct = default)
    {
        var (note, _) = await access.FindNoteAsync(noteId);
        return note is null ? AppResult<AppNote>.NotFound() : AppResult<AppNote>.Ok((await RecordsAsync([note], ct))[0]);
    }

    public async Task<IReadOnlyList<AppSharedNote>> SharedAsync(CancellationToken ct = default)
    {
        var id = me.RequiredId;
        var scope = await access.ScopeAsync();
        var visible = await access.VisibleNotesAsync();
        var shared = await visible.AsNoTracking().Where(n => n.OwnerId != id).Include(n => n.Owner).OrderBy(n => n.Title).ToListAsync(ct);
        return shared.Select(n => new AppSharedNote(n.Id, n.Title, TypeName(n.Type), n.Owner?.DisplayName ?? string.Empty, scope.For(n) == Access.Edit ? "edit" : "read", RevisionOf(n.UpdateDate))).ToList();
    }

    public async Task<AppResult<AppNote>> CreateAsync(AppNoteInput input, CancellationToken ct = default)
    {
        var owner = me.RequiredId;
        var title = (input.Title ?? string.Empty).Trim();
        if (TitleProblem(title) is { } problem)
        {
            return AppResult<AppNote>.Invalid("title", problem);
        }

        if (input.FolderId is { } folderId && !await OwnFolderAsync(folderId, ct))
        {
            return AppResult<AppNote>.Invalid("folderId", "This folder does not exist.");
        }

        var note = new Note { OwnerId = owner, FolderId = input.FolderId, Title = title, CreateUserId = owner };
        switch (input.Type)
        {
            case "markdown" or "text" or null:
                if ((input.Content ?? string.Empty).Length > NoteService.MaxTextLength)
                {
                    return AppResult<AppNote>.Invalid("content", "The text is too long.");
                }

                note.Type = input.Type == "text" ? NoteType.PlainText : NoteType.Markdown;
                note.Content = input.Content ?? string.Empty;
                await notes.SaveAsync(note, null, null);
                break;
            case "protected":
                if (Decode(input.Bytes) is not { } bytes || !ProtectedNotes.IsWellFormed(bytes))
                {
                    return AppResult<AppNote>.Invalid("bytes", "That is no note protected with a password.");
                }

                if (bytes.Length > notes.MaxFileBytes)
                {
                    return AppResult<AppNote>.Invalid("bytes", "The note is too big for this server.");
                }

                await notes.SaveAsync(note, File(title + ProtectedNotes.Extension, bytes), null);
                break;
            default:
                return AppResult<AppNote>.Invalid("type", "An app makes Markdown, plain text or protected notes.");
        }

        return AppResult<AppNote>.Ok((await RecordsAsync([note], ct))[0], 201);
    }

    public async Task<AppResult<AppNote>> UpdateAsync(long noteId, AppNoteInput input, CancellationToken ct = default)
    {
        var (note, level) = await access.FindNoteAsync(noteId, Access.Edit, track: true);
        if (note is null)
        {
            return AppResult<AppNote>.NotFound();
        }

        if (await StaleAsync(note, input.Base, ct) is { } stale)
        {
            return stale;
        }

        if (input.Content is not null && note.Type == NoteType.Protected)
        {
            // a device that had the note as plain text never turns it back: it keeps its text apart (ThixNote's conflict copy)
            return AppResult<AppNote>.Conflict((await RecordsAsync([note], ct))[0], "This note is protected with a password. The text was not saved.", "protected");
        }

        if (input.Content is not null && note.Type is not (NoteType.Markdown or NoteType.PlainText))
        {
            return AppResult<AppNote>.Invalid("content", "An app changes the text of Markdown and plain text notes only.");
        }

        if (input.Bytes is not null && note.Type != NoteType.Protected)
        {
            return AppResult<AppNote>.Invalid("bytes", "Protect the note first (protect).");
        }

        if (input.Title is not null)
        {
            var title = input.Title.Trim();
            if (TitleProblem(title) is { } problem)
            {
                return AppResult<AppNote>.Invalid("title", problem);
            }

            note.Title = title;
        }

        if (input.FolderId is not null || input.NoFolder == true)
        {
            if (level != Access.Owner)
            {
                return AppResult<AppNote>.Invalid("folderId", "Only the owner moves a note.");
            }

            if (input.FolderId is { } folderId && !await OwnFolderAsync(folderId, ct))
            {
                return AppResult<AppNote>.Invalid("folderId", "This folder does not exist.");
            }

            note.FolderId = input.NoFolder == true ? null : input.FolderId;
        }

        if (input.Content is not null)
        {
            if (input.Content.Length > NoteService.MaxTextLength)
            {
                return AppResult<AppNote>.Invalid("content", "The text is too long.");
            }

            note.Content = input.Content;
        }

        if (input.Bytes is not null)
        {
            if (Decode(input.Bytes) is not { } bytes || await protectedNotes.SaveAsync(note, bytes, notes.MaxFileBytes) is { } problem)
            {
                return AppResult<AppNote>.Invalid("bytes", "That is no note protected with a password, or it is too big.");
            }
        }

        await notes.SaveAsync(note, null, null);
        return AppResult<AppNote>.Ok((await RecordsAsync([note], ct))[0]);
    }

    public async Task<AppResult<long>> DeleteAsync(long noteId, string? revision, CancellationToken ct = default)
    {
        var (note, level) = await access.FindNoteAsync(noteId, Access.Owner, track: true);
        if (note is null || level != Access.Owner)
        {
            return AppResult<long>.NotFound();
        }

        if (revision is not null && RevisionOf(note.UpdateDate) != revision)
        {
            return AppResult<long>.Conflict((await RecordsAsync([note], ct))[0], "This note was changed somewhere else in the meantime.");
        }

        await notes.DeleteAsync(note);
        return AppResult<long>.Ok(note.Id);
    }

    public async Task<AppResult<AppNote>> ProtectAsync(long noteId, AppNoteInput input, CancellationToken ct = default)
    {
        var (note, level) = await access.FindNoteAsync(noteId, Access.Owner, track: true);
        if (note is null || level != Access.Owner)
        {
            return AppResult<AppNote>.NotFound();
        }

        if (await StaleAsync(note, input.Base, ct) is { } stale)
        {
            return stale;
        }

        if (Decode(input.Bytes) is not { } bytes)
        {
            return AppResult<AppNote>.Invalid("bytes", "That is no note protected with a password.");
        }

        if (await protectedNotes.ProtectAsync(note, bytes, notes.MaxFileBytes) is { } problem)
        {
            return AppResult<AppNote>.Invalid("bytes", problem);
        }

        return AppResult<AppNote>.Ok((await RecordsAsync([note], ct))[0]);
    }

    public async Task<AppResult<AppNote>> UnprotectAsync(long noteId, AppNoteInput input, CancellationToken ct = default)
    {
        var (note, level) = await access.FindNoteAsync(noteId, Access.Owner, track: true);
        if (note is null || level != Access.Owner)
        {
            return AppResult<AppNote>.NotFound();
        }

        if (await StaleAsync(note, input.Base, ct) is { } stale)
        {
            return stale;
        }

        if (await protectedNotes.UnprotectAsync(note, input.Content ?? string.Empty) is { } problem)
        {
            return AppResult<AppNote>.Invalid("content", problem);
        }

        return AppResult<AppNote>.Ok((await RecordsAsync([note], ct))[0]);
    }

    public async Task<AppResult<AppFolder>> CreateFolderAsync(AppFolderInput input, CancellationToken ct = default)
    {
        var owner = me.RequiredId;
        var name = (input.Name ?? string.Empty).Trim();
        if (FolderNameProblem(name) is { } problem)
        {
            return AppResult<AppFolder>.Invalid("name", problem);
        }

        if (input.ParentId is { } parent && await ParentProblemAsync(owner, null, parent, ct) is { } parentProblem)
        {
            return AppResult<AppFolder>.Invalid("parentId", parentProblem);
        }

        var folder = new Folder { OwnerId = owner, ParentId = input.ParentId, Name = name, CreateUserId = owner };
        db.Folders.Add(folder);
        await db.SaveChangesAsync(ct);
        return AppResult<AppFolder>.Ok(Folder(folder), 201);
    }

    public async Task<AppResult<AppFolder>> UpdateFolderAsync(long folderId, AppFolderInput input, CancellationToken ct = default)
    {
        var owner = me.RequiredId;
        var folder = await db.Folders.FirstOrDefaultAsync(f => f.Id == folderId && f.OwnerId == owner, ct);
        if (folder is null)
        {
            return AppResult<AppFolder>.NotFound();
        }

        if (input.Base is not null && RevisionOf(folder.UpdateDate) != input.Base)
        {
            return AppResult<AppFolder>.Conflict(Folder(folder), "This folder was changed somewhere else in the meantime.");
        }

        if (input.Name is not null)
        {
            var name = input.Name.Trim();
            if (FolderNameProblem(name) is { } problem)
            {
                return AppResult<AppFolder>.Invalid("name", problem);
            }

            folder.Name = name;
        }

        if (input.ParentId is { } parent)
        {
            if (await ParentProblemAsync(owner, folder.Id, parent, ct) is { } parentProblem)
            {
                return AppResult<AppFolder>.Invalid("parentId", parentProblem);
            }

            folder.ParentId = parent;
        }
        else if (input.Top == true)
        {
            folder.ParentId = null;
        }

        await db.SaveChangesAsync(ct);
        return AppResult<AppFolder>.Ok(Folder(folder));
    }

    /// <summary>A folder with everything in it goes into the trash (its notes can be restored there), as on the folder's page.</summary>
    public async Task<AppResult<long>> DeleteFolderAsync(long folderId, CancellationToken ct = default)
    {
        var folder = await db.Folders.FirstOrDefaultAsync(f => f.Id == folderId && f.OwnerId == me.RequiredId, ct);
        if (folder is null)
        {
            return AppResult<long>.NotFound();
        }

        await folders.DeleteTreeAsync(folder);
        return AppResult<long>.Ok(folder.Id);
    }

    public async Task<IReadOnlyList<(string Kind, string OldKey, long NewId)>> LegacyIdsAsync(CancellationToken ct = default)
        => await imports.LegacyIdsAsync(me.RequiredId, ct);

    private async Task<AppResult<AppNote>?> StaleAsync(Note note, string? revision, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(revision))
        {
            return AppResult<AppNote>.Invalid("base", "Send the revision of the note you changed (base).");
        }

        return RevisionOf(note.UpdateDate) == revision
            ? null
            : AppResult<AppNote>.Conflict((await RecordsAsync([note], ct))[0], "This note was changed somewhere else in the meantime.");
    }

    private async Task<List<AppNote>> RecordsAsync(IReadOnlyList<Note> list, CancellationToken ct)
    {
        var ids = list.Select(n => n.Id).ToList();
        var protectedIds = list.Where(n => n.Type == NoteType.Protected).Select(n => n.Id).ToList();
        var files = protectedIds.Count == 0 ? new Dictionary<long, byte[]>()
            : await db.NoteFiles.AsNoTracking().Where(f => protectedIds.Contains(f.NoteId)).ToDictionaryAsync(f => f.NoteId, f => f.Data, ct);
        var tags = await db.NoteTags.AsNoTracking().Where(t => ids.Contains(t.NoteId)).Select(t => new { t.NoteId, t.Tag!.Name }).ToListAsync(ct);
        var mine = me.Id;
        return list.Select(n =>
        {
            var text = n.Type is NoteType.Markdown or NoteType.PlainText ? n.Content : null;
            var bytes = files.GetValueOrDefault(n.Id);
            var hash = bytes is not null ? NoteItems.HashOf(bytes) : NoteItems.HashOf(text ?? string.Empty);
            return new AppNote(
                n.Id,
                n.OwnerId == mine ? n.FolderId : null,
                n.Title,
                TypeName(n.Type),
                text,
                bytes is null ? null : Convert.ToBase64String(bytes),
                hash,
                RevisionOf(n.UpdateDate),
                n.UpdateSource,
                text is not null ? Encoding.UTF8.GetByteCount(text) : n.FileSize,
                n.IsFavorite && n.OwnerId == mine,
                tags.Where(t => t.NoteId == n.Id).Select(t => t.Name).Order(StringComparer.OrdinalIgnoreCase).ToList());
        }).ToList();
    }

    private static AppFolder Folder(Folder f) => new(f.Id, f.ParentId, f.Name, RevisionOf(f.UpdateDate));

    private async Task<bool> OwnFolderAsync(long folderId, CancellationToken ct) => await db.Folders.AnyAsync(f => f.Id == folderId && f.OwnerId == me.RequiredId, ct);

    private async Task<string?> ParentProblemAsync(long owner, long? self, long parent, CancellationToken ct)
    {
        var refs = await folders.RefsAsync(owner);
        if (refs.All(r => r.Id != parent))
        {
            return "This folder does not exist.";
        }

        if (self is { } id && FolderTree.SelfAndDescendants(refs, id).Contains(parent))
        {
            return "A folder cannot be moved into itself or into one of its subfolders.";
        }

        return FolderTree.PathTo(refs, parent).Count >= FolderService.MaxDepth ? $"Folders can be nested {FolderService.MaxDepth} levels deep." : null;
    }

    private static string? TitleProblem(string title)
        => title.Length == 0 ? "Please give the note a title." : title.Length > NoteService.MaxTitleLength ? $"The title is too long ({NoteService.MaxTitleLength} characters at most)." : null;

    private static string? FolderNameProblem(string name)
        => name.Length == 0 ? "Please enter a name." : name.Length > 120 ? "The name is too long (120 characters at most)." : null;

    private static DateTime ParseRevision(string? revision)
        => long.TryParse(revision, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var micro) && micro > 0
            ? new DateTime(Math.Min(micro * 10, DateTime.MaxValue.Ticks), DateTimeKind.Utc)
            : DateTime.MinValue;

    private static byte[]? Decode(string? base64)
    {
        try
        {
            return string.IsNullOrEmpty(base64) ? null : Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static FormFile File(string name, byte[] data)
        => new(new MemoryStream(data), 0, data.Length, "file", name) { Headers = new HeaderDictionary(), ContentType = ProtectedNotes.ContentType };
}
