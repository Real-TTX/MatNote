using System.Security.Cryptography;
using MatNote.Data;
using MatNote.Services.Export;
using Microsoft.EntityFrameworkCore;
using ThixNote.Domain;

namespace MatNote.Services;

/// <summary>An item of another store: its key, its data (for a note: <see cref="NoteData"/> as JSON), when it was changed, whether it is a tombstone.</summary>
public sealed record NoteImportItem(string Key, string? Data, DateTime UpdatedAt, bool IsDeleted = false);

/// <summary>What one move took and what it could not.</summary>
public sealed record NoteImportResult(bool Ran, int Notes, int Folders, int Protected, int Skipped, int Cut);

/// <summary>
/// Moves the notes of another store into MatNote for one person, once (docs/CLOUD-MODULE.md 1.4, the product side): MatCloud's items of the app <c>note</c> –
/// <c>folders</c> (key = a path) and <c>notes</c> (<see cref="NoteData"/> of ThixNote.Domain). Every folder path becomes a chain of the person's folders (empty ones too);
/// <c>Title.md</c> becomes a Markdown note, <c>Title.txt</c> plain text, <c>Title.txts</c> a protected note with its bytes as they are. Created and changed keep the
/// item's time. Tombstones and the marker <c>"unprotected"</c> are not taken; what cannot be taken is counted, never thrown. Every note and folder keeps its old key in
/// <see cref="LegacyId"/>; <see cref="NoteImport"/> makes it run once per person and source. One transaction: all or nothing.
/// </summary>
public sealed class NoteImportService(NoteDb db, Export.INotePreview preview)
{
    /// <summary>The source of MatCloud's module Note.</summary>
    public const string MatCloudNote = "matcloud-note";

    /// <summary>How long the old keys are kept.</summary>
    public static readonly TimeSpan LegacyIdLife = TimeSpan.FromDays(90);

    public async Task<NoteImportResult> ImportAsync(long personId, string source, IReadOnlyCollection<NoteImportItem> folders, IReadOnlyCollection<NoteImportItem> notes, CancellationToken ct = default)
    {
        if (await db.NoteImports.AsNoTracking().FirstOrDefaultAsync(i => i.PersonId == personId && i.Source == source, ct) is { } done)
        {
            return new NoteImportResult(false, done.Notes, done.Folders, done.Protected, done.Skipped, done.Cut);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var map = new Dictionary<string, Folder>(StringComparer.OrdinalIgnoreCase);
        var made = new List<(string Key, Folder Folder)>();
        int cut = 0, skipped = 0, prot = 0;

        async Task<Folder?> FolderOf(string path, DateTime when)
        {
            var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > FolderService.MaxDepth)
            {
                // deeper than MatNote allows: merged into the folder at the deepest level it keeps
                parts = parts[..FolderService.MaxDepth];
                cut++;
            }

            Folder? parent = null;
            var at = string.Empty;
            foreach (var part in parts)
            {
                at = at.Length == 0 ? part : at + "/" + part;
                if (!map.TryGetValue(at, out var folder))
                {
                    var name = part.Length > 120 ? part[..120] : part;
                    cut += name.Length < part.Length ? 1 : 0;
                    folder = new Folder { OwnerId = personId, ParentId = parent?.Id, Name = name, CreateDate = when, CreateUserId = personId };
                    db.Folders.Add(folder);
                    await db.SaveChangesAsync(ct);
                    map[at] = folder;
                }

                parent = folder;
            }

            return parent;
        }

        foreach (var item in folders.Where(f => !f.IsDeleted).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (await FolderOf(item.Key, item.UpdatedAt) is { } folder)
            {
                made.Add((item.Key, folder));
            }
        }

        var moved = new List<(NoteImportItem Item, Note Note, byte[]? Bytes)>();
        foreach (var item in notes.Where(n => !n.IsDeleted))
        {
            if (Read(item) is not { } read)
            {
                skipped++;
                continue;
            }

            var folder = read.Folder.Length == 0 ? null : await FolderOf(read.Folder, item.UpdatedAt);
            var title = read.Title.Length > NoteService.MaxTitleLength ? read.Title[..NoteService.MaxTitleLength] : read.Title;
            cut += title.Length < read.Title.Length ? 1 : 0;
            var note = new Note { OwnerId = personId, FolderId = folder?.Id, Title = title, Type = read.Type, Content = read.Content ?? string.Empty, CreateDate = item.UpdatedAt, CreateUserId = personId };
            if (read.Bytes is { } bytes)
            {
                prot++;
                note.FileName = FileNames.Safe(title) + ProtectedNotes.Extension;
                note.ContentType = ProtectedNotes.ContentType;
                note.FileSize = bytes.Length;
            }
            else
            {
                note.SearchText = await preview.BuildSearchTextAsync(note, null, ct);
            }

            db.Notes.Add(note);
            moved.Add((item, note, read.Bytes));
        }

        await db.SaveChangesAsync(ct);
        foreach (var (_, note, bytes) in moved.Where(m => m.Bytes is not null))
        {
            db.NoteFiles.Add(new NoteFile { NoteId = note.Id, Data = bytes!, Sha256 = Convert.ToHexString(SHA256.HashData(bytes!)).ToLowerInvariant() });
        }

        db.LegacyIds.AddRange(made.Select(m => new LegacyId { PersonId = personId, Kind = "folder", OldKey = Clamp(m.Key, 200), NewId = m.Folder.Id }));
        db.LegacyIds.AddRange(moved.Select(m => new LegacyId { PersonId = personId, Kind = "note", OldKey = Clamp(m.Item.Key, 200), NewId = m.Note.Id }));
        var result = new NoteImportResult(true, moved.Count, map.Count, prot, skipped, cut);
        db.NoteImports.Add(new NoteImport { PersonId = personId, Source = source, Notes = result.Notes, Folders = result.Folders, Protected = result.Protected, Skipped = skipped, Cut = cut });
        await db.SaveChangesAsync(ct);

        // the time of the item, not of the move (the audit columns set "now" on every save)
        foreach (var (item, note, _) in moved)
        {
            await db.Notes.Where(n => n.Id == note.Id).ExecuteUpdateAsync(s => s.SetProperty(n => n.UpdateDate, item.UpdatedAt), ct);
        }

        await transaction.CommitAsync(ct);
        return result;
    }

    /// <summary>Whether the notes of the source moved for the person already (cheap: a host asks it at every visit).</summary>
    public Task<bool> DoneAsync(long personId, string source, CancellationToken ct = default)
        => db.NoteImports.AnyAsync(i => i.PersonId == personId && i.Source == source, ct);

    /// <summary>The new id of a moved note or folder by its old key (<c>note</c> or <c>folder</c>), while the old keys are kept.</summary>
    public async Task<long?> NewIdAsync(long personId, string kind, string oldKey, CancellationToken ct = default)
        => await db.LegacyIds.AsNoTracking().Where(l => l.PersonId == personId && l.Kind == kind && l.OldKey == oldKey).Select(l => (long?)l.NewId).FirstOrDefaultAsync(ct);

    /// <summary>The people whose notes moved from <paramref name="source"/> longer ago than <paramref name="age"/> and whose old items are still kept there.</summary>
    public async Task<IReadOnlyList<long>> SourcesToRemoveAsync(string source, TimeSpan age, CancellationToken ct = default)
    {
        var limit = DateTime.UtcNow - age;
        return await db.NoteImports.AsNoTracking().Where(i => i.Source == source && i.SourceRemovedDate == null && i.CreateDate < limit).Select(i => i.PersonId).ToListAsync(ct);
    }

    /// <summary>The host removed the old items of the person's source.</summary>
    public Task MarkSourceRemovedAsync(long personId, string source, CancellationToken ct = default)
        => db.NoteImports.Where(i => i.PersonId == personId && i.Source == source).ExecuteUpdateAsync(s => s.SetProperty(i => i.SourceRemovedDate, DateTime.UtcNow), ct);

    /// <summary>The old keys of a person's moved notes and folders (kind, old key, new id), for a device that renames its copy once.</summary>
    public async Task<IReadOnlyList<(string Kind, string OldKey, long NewId)>> LegacyIdsAsync(long personId, CancellationToken ct = default)
        => (await db.LegacyIds.AsNoTracking().Where(l => l.PersonId == personId).OrderBy(l => l.Id).Select(l => new { l.Kind, l.OldKey, l.NewId }).ToListAsync(ct))
            .Select(l => (l.Kind, l.OldKey, l.NewId)).ToList();

    private sealed record ReadNote(string Folder, string Title, NoteType Type, string? Content, byte[]? Bytes);

    /// <summary>A note of the item, or null when it is none: no path, neither text nor bytes (or both), bytes that are no protected note, a .txts without bytes.</summary>
    private static ReadNote? Read(NoteImportItem item)
    {
        if (NoteItems.Parse(item.Data) is not { } data || string.IsNullOrWhiteSpace(data.Path) || (data.Bytes is null) == (data.Content is null))
        {
            return null;
        }

        var path = data.Path.Replace('\\', '/').Trim('/');
        var slash = path.LastIndexOf('/');
        var folder = slash < 0 ? string.Empty : path[..slash];
        var file = slash < 0 ? path : path[(slash + 1)..];
        var dot = file.LastIndexOf('.');
        var title = (dot > 0 ? file[..dot] : file).Trim();
        var extension = dot > 0 ? file[dot..].ToLowerInvariant() : string.Empty;
        if (title.Length == 0)
        {
            return null;
        }

        if (extension == ProtectedNotes.Extension || data.Bytes is not null)
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(data.Bytes ?? string.Empty);
            }
            catch (FormatException)
            {
                return null;
            }

            return extension == ProtectedNotes.Extension && ProtectedNotes.IsWellFormed(bytes) ? new ReadNote(folder, title, NoteType.Protected, null, bytes) : null;
        }

        return new ReadNote(folder, title, extension == ".txt" ? NoteType.PlainText : NoteType.Markdown, data.Content, null);
    }

    private static string Clamp(string text, int max) => text.Length <= max ? text : text[..max];
}
