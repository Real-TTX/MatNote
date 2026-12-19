using System.Text;
using MatNote.Data;
using MatNote.Services.Export;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services.Drive;

/// <summary>
/// The direction Drive → MatNote (docs/DRIVE.md step 3), before the other one in every round: what was written, named, moved, made or deleted on the Drive since the last sync
/// becomes a change of the notes. Each side is compared with the last sync (<see cref="DriveFile"/>), not with the other side: only one changed – it goes over; both did – the
/// name and the place are MatNote's, and of two texts both stay (the one of the file as a note of its own). An edit on one side is stronger than a deletion on the other.
/// </summary>
public sealed partial class DriveSync
{
    /// <summary>More files than this do not become notes at once without asking.</summary>
    public const int ManyArrivals = 100;

    private const int MaxDirectories = 2000;
    public const long MaxTextBytes = 4L * NoteService.MaxTextLength;

    /// <summary>
    /// The links of the file are as somebody wrote them on the Drive: right, but maybe spelled another way than MatNote would. No reason to write the file – until one of
    /// their targets gets another path: at the end of the incoming part the mark becomes the stamp of the paths they lead to now (<see cref="StampsAsync"/>).
    /// </summary>
    private const string AsWritten = "=";

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    private async Task IncomingAsync(CancellationToken ct)
    {
        var folders = await FoldersAsync(ct);
        var notes = await NotesAsync(folders, ct);
        await BasesAsync(folders, notes, ct);
        _before = PathsBefore();
        await KnowFoldersAsync(folders, ct);
        await KnowNotesAsync(folders, notes, ct);
        await DirectoriesAsync(ct);
        await ComeBackAsync(ct);
        await LeftAsync(ct);
        var written = await ContentsAsync(ct);
        await PlacesAsync(ct);
        written |= await ArrivalsAsync(ct);
        if (written)
        {
            await RelinkAsync(ct);
        }

        await EmptyFoldersAsync(ct);
        await StampsAsync(ct);
    }

    /// <summary>The paths of the notes' files at the last sync, by the note.</summary>
    private Dictionary<long, string> _before = [];

    // ------------------------------------------------------------------------------------------------------------------------ what is known

    /// <summary>What MatNote takes for a note: <c>.md</c>, <c>.txt</c> and <c>.txts</c>; hidden files, and those a program has open, are none.</summary>
    public static NoteType? TypeOf(string fileName)
        => IsHidden(fileName) ? null : Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".md" => NoteType.Markdown,
            ".txt" => NoteType.PlainText,
            ProtectedNotes.Extension => NoteType.Protected,
            _ => null,
        };

    /// <summary>
    /// A file of a Drive as a new note of a person, at the top (it stays a file of its own: nothing connects the two). Null when it is none MatNote takes: another kind of
    /// file, no UTF-8 text, too long.
    /// </summary>
    public static async Task<Note?> CopyAsync(NoteService notes, long personId, string fileName, byte[] bytes)
    {
        if (TypeOf(fileName) is not { } type || TitleOf(fileName) is not { Length: > 0 } title)
        {
            return null;
        }

        var note = new Note { OwnerId = personId, CreateUserId = personId, Title = title, Type = type };
        if (type == NoteType.Protected)
        {
            if (!ProtectedNotes.IsWellFormed(bytes))
            {
                return null;
            }

            await notes.SaveAsync(note, FileOf(bytes, title), null);
            return note;
        }

        if (TextOf(bytes) is not { } text)
        {
            return null;
        }

        note.Content = text;
        await notes.SaveAsync(note, null, null);
        return note;
    }

    private static bool IsHidden(string name) => name.StartsWith('.') || name.StartsWith("~", StringComparison.Ordinal);

    private static string TitleOf(string fileName)
    {
        var title = Path.GetFileNameWithoutExtension(fileName).Trim();
        return title.Length > NoteService.MaxTitleLength ? title[..NoteService.MaxTitleLength] : title;
    }

    private bool IsOurs(long itemId) => _files.Any(f => f.ItemId == itemId);

    private DriveFile? DirectoryRow(long itemId) => _files.FirstOrDefault(f => f.FolderId is not null && f.ItemId == itemId);

    /// <summary>The folder of MatNote a directory on the Drive is (the chosen folder: null, or the connected one); false when it is none.</summary>
    private bool TryFolderOf(long? itemId, out long? folderId)
    {
        folderId = connection.FolderId;
        if (itemId == connection.RootItemId)
        {
            return true;
        }

        folderId = itemId is { } id ? DirectoryRow(id)?.FolderId : null;
        return folderId is not null && _liveFolders.Contains(folderId.Value);
    }

    /// <summary>The path of an item below the chosen folder, with the names it has on the Drive; null when it is not below it.</summary>
    private string? PathThere(DriveEntry entry)
    {
        var path = entry.Name;
        for (var depth = 0; depth < 100; depth++)
        {
            if (entry.ParentId == connection.RootItemId)
            {
                return path;
            }

            if (entry.ParentId is not { } parent || !_there.TryGetValue(parent, out entry!))
            {
                return null;
            }

            path = entry.Name + "/" + path;
        }

        return null;
    }

    /// <summary>The notes by the paths their files have on the Drive now: what a link in a file leads to.</summary>
    private Func<string, long?> NotesThere()
    {
        var notes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var file in _files.Where(f => f.NoteId is not null))
        {
            if (_there.TryGetValue(file.ItemId, out var entry) && PathThere(entry) is { } path)
            {
                notes[FileNames.Key(path)] = file.NoteId!.Value;
            }
        }

        return path => notes.TryGetValue(FileNames.Key(path), out var id) ? id : null;
    }

    private Dictionary<long, string> PathsBefore()
    {
        var directories = _files.Where(f => f.FolderId is not null).ToDictionary(f => f.ItemId);
        var paths = new Dictionary<long, string>();
        foreach (var file in _files.Where(f => f.NoteId is not null))
        {
            var path = file.Name;
            var at = file.ParentItemId;
            for (var depth = 0; at != connection.RootItemId && depth < 100 && directories.TryGetValue(at, out var directory); depth++)
            {
                path = directory.Name + "/" + path;
                at = directory.ParentItemId;
            }

            if (at == connection.RootItemId)
            {
                paths[file.NoteId!.Value] = path;
            }
        }

        return paths;
    }

    /// <summary>What the links of files that came from the Drive lead to now.</summary>
    private async Task StampsAsync(CancellationToken ct)
    {
        var written = _files.Where(f => f.NoteId is not null && f.LinkStamp == AsWritten).ToList();
        if (written.Count == 0)
        {
            return;
        }

        var links = await LinksAsync(ct);
        var paths = _files.Where(f => f.NoteId is not null && _there.ContainsKey(f.ItemId)).ToDictionary(f => f.NoteId!.Value, f => PathThere(_there[f.ItemId]));
        foreach (var file in written)
        {
            file.LinkStamp = paths.GetValueOrDefault(file.NoteId!.Value) is { } path && file.IsReadable ? LinkStamp(path, links[file.NoteId.Value], paths.GetValueOrDefault) : string.Empty;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The notes each note links to, itself too (the backlinks do not know that one, but its file does).</summary>
    private async Task<ILookup<long, long>> LinksAsync(CancellationToken ct)
    {
        var mine = db.Notes.AsNoTracking().Where(n => n.OwnerId == connection.PersonId);
        var links = await db.NoteLinks.AsNoTracking().Where(l => mine.Any(n => n.Id == l.SourceNoteId)).Select(l => new { l.SourceNoteId, l.TargetNoteId }).ToListAsync(ct);
        var selves = await mine.Where(n => n.Content.Contains("(note:" + n.Id.ToString() + ")")).Select(n => n.Id).ToListAsync(ct);
        return links.Select(l => (Source: l.SourceNoteId, Target: l.TargetNoteId)).Concat(selves.Select(id => (Source: id, Target: id))).ToLookup(l => l.Source, l => l.Target);
    }

    private long? NoteOfAddress(string url)
        => connection.NoteAddress.Length > 0 && url.StartsWith(connection.NoteAddress, StringComparison.OrdinalIgnoreCase)
           && long.TryParse(url.AsSpan(connection.NoteAddress.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>The text of a file, or null when it is none MatNote can give back as it was: not UTF-8, with a zero character, too long.</summary>
    private static string? TextOf(byte[] bytes)
    {
        try
        {
            var text = Strict.GetString(bytes);
            text = text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
            return text.Length > NoteService.MaxTextLength || text.Contains('\0') ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>A note to change, as it is in this moment (never an older copy this context still knows).</summary>
    private async Task<Note?> NoteAsync(long id, CancellationToken ct)
    {
        if (db.Notes.Local.FirstOrDefault(n => n.Id == id) is { } old)
        {
            db.Entry(old).State = EntityState.Detached;
        }

        return await db.Notes.FirstOrDefaultAsync(n => n.Id == id && n.OwnerId == connection.PersonId, ct);
    }

    /// <summary>What <see cref="DriveFile.NoteHash"/> is for a note now.</summary>
    private async Task<string> HashOfAsync(Note note, CancellationToken ct) => note.Type == NoteType.Protected ? HashOf(await BytesOfAsync(note.Id, ct)) : HashOf(Encoding.UTF8.GetBytes(note.Content));

    private async Task<byte[]> BytesOfAsync(long noteId, CancellationToken ct)
        => await db.NoteFiles.AsNoTracking().Where(f => f.NoteId == noteId).Select(f => f.Data).FirstOrDefaultAsync(ct) ?? [];

    /// <summary>Rows from before these columns were kept (step 2): their last sync is what MatNote wrote.</summary>
    private async Task BasesAsync(List<ArchiveFolder> folders, List<NoteRow> notes, CancellationToken ct)
    {
        foreach (var file in _files.Where(f => f.ParentItemId == 0))
        {
            if (file.FolderId is { } folderId && folders.FirstOrDefault(f => f.Id == folderId) is { } folder)
            {
                file.ParentItemId = DirectoryItem(folder.ParentId);
                file.Title = NoteFileTree.Fits(file.Name, FileNames.Safe(folder.Name, "folder"), directory: true) ? folder.Name : string.Empty;
            }
            else if (file.NoteId is { } noteId && notes.FirstOrDefault(n => n.Id == noteId) is { } row && await NoteAsync(noteId, ct) is { } note)
            {
                file.ParentItemId = DirectoryItem(row.FolderId);
                file.Title = NoteFileTree.Fits(file.Name, NameOf(row), directory: false) ? row.Title : string.Empty;
                file.NoteHash = file.NoteDate == note.UpdateDate ? await HashOfAsync(note, ct) : "?";
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Folders that have no directory yet, but one of their name is there: the same (a Drive that is connected again, a folder both sides made).</summary>
    private async Task KnowFoldersAsync(List<ArchiveFolder> folders, CancellationToken ct)
    {
        var inScope = folders.Select(f => f.Id).ToHashSet();
        var waiting = folders.Where(f => _files.All(x => x.FolderId != f.Id)).ToList();
        for (var found = true; found;)
        {
            found = false;
            foreach (var folder in waiting.ToList())
            {
                if (folder.ParentId is { } p && p != connection.FolderId && inScope.Contains(p) && _files.All(f => f.FolderId != p))
                {
                    continue; // its parent first
                }

                var parent = DirectoryItem(folder.ParentId);
                var key = FileNames.Key(FileNames.Safe(folder.Name, "folder"));
                waiting.Remove(folder);
                if (_there.Values.FirstOrDefault(e => e.IsFolder && e.ParentId == parent && FileNames.Key(e.Name) == key && !IsOurs(e.Id)) is { } entry)
                {
                    await AddAsync(new DriveFile { FolderId = folder.Id, ItemId = entry.Id, Name = entry.Name, ParentItemId = parent, Title = folder.Name }, ct);
                    found = true;
                }
            }
        }
    }

    /// <summary>
    /// Notes that have no file yet, but there is one of their name that says the same: that one, not a second. First by the bytes MatNote would write, then by the text – a
    /// file may say the same in another spelling (line ends, the form of a link).
    /// </summary>
    private async Task KnowNotesAsync(List<ArchiveFolder> folders, List<NoteRow> notes, CancellationToken ct)
    {
        var waiting = notes.Where(n => _files.All(f => f.NoteId != n.Id) && _gone.All(f => f.NoteId != n.Id))
            .Where(n => n.FolderId is null || n.FolderId == connection.FolderId || _files.Any(f => f.FolderId == n.FolderId)).ToList();
        if (waiting.Count == 0 || _there.Values.All(e => e.IsFolder || IsOurs(e.Id)))
        {
            return;
        }

        var tree = Build(folders, notes);
        foreach (var byText in new[] { false, true, true })
        {
            foreach (var note in waiting.ToList())
            {
                var parent = DirectoryItem(note.FolderId);
                foreach (var entry in _there.Values.Where(e => !e.IsFolder && e.ParentId == parent && NoteFileTree.Fits(e.Name, NameOf(note), directory: false) && !IsOurs(e.Id))
                             .OrderBy(e => e.Name.Length).ThenBy(e => e.Name, StringComparer.Ordinal).ToList())
                {
                    var path = PathThere(entry)!;
                    var (bytes, hash) = await RenderAsync(note, path, tree, ct);
                    var same = HashOf(bytes) == entry.Sha256;
                    if (!same && byText && note.Type != NoteType.Protected && entry.Size <= MaxTextBytes && await drive.ReadAsync(entry.Id, ct) is { } there && TextOf(there) is { } text)
                    {
                        same = HashOf(Encoding.UTF8.GetBytes(NoteFileLinks.ToNote(note.Type, text, path, NotesThere(), NoteOfAddress))) == hash;
                    }

                    if (same)
                    {
                        var file = new DriveFile { NoteId = note.Id, ItemId = entry.Id, Name = entry.Name, ParentItemId = parent };
                        Synced(file, note.Title, note.Type, note.UpdateDate, hash, entry.Sha256 ?? string.Empty, AsWritten);
                        await AddAsync(file, ct);
                        waiting.Remove(note);
                        break;
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------------ directories

    /// <summary>Directories that were made, renamed or moved on the Drive, from the top down.</summary>
    private async Task DirectoriesAsync(CancellationToken ct)
    {
        var refs = await folderService.RefsAsync(connection.PersonId);
        var children = _there.Values.Where(e => e.ParentId is not null).ToLookup(e => e.ParentId!.Value);
        var level = new Queue<DriveEntry>(Below(connection.RootItemId));
        IEnumerable<DriveEntry> Below(long item) => children[item].Where(e => e.IsFolder).OrderBy(e => e.Name, StringComparer.Ordinal);

        // a directory that holds only other things (pictures, programs) is no folder of notes; an empty one is, somebody is about to use it
        bool HoldsNotes(long item) => children[item].Any(e => IsOurs(e.Id) || (e.IsFolder ? HoldsNotes(e.Id) : TypeOf(e.Name) is not null));
        bool HoldsNewNotes(long item) => children[item].Any(e => e.IsFolder ? HoldsNewNotes(e.Id) : TypeOf(e.Name) is not null && !IsOurs(e.Id));

        while (level.TryDequeue(out var entry))
        {
            ct.ThrowIfCancellationRequested();
            var row = DirectoryRow(entry.Id);
            if (row is not null && !_liveFolders.Contains(row.FolderId!.Value))
            {
                if (!HoldsNewNotes(entry.Id))
                {
                    continue; // deleted in MatNote: the other direction clears it away
                }

                await ForgetAsync(row, ct); // somebody put notes into it meanwhile: it stays, as a new folder
                row = null;
            }

            if (row is null)
            {
                if (!TryFolderOf(entry.ParentId, out var parent) || DepthOf(refs, parent) >= FolderService.MaxDepth || (children[entry.Id].Any() && !HoldsNotes(entry.Id)))
                {
                    continue;
                }

                var folder = new Folder { OwnerId = connection.PersonId, ParentId = parent, Name = entry.Name.Length > 120 ? entry.Name[..120] : entry.Name };
                db.Folders.Add(folder);
                await db.SaveChangesAsync(ct);
                refs.Add(new FolderRef(folder.Id, parent));
                _liveFolders.Add(folder.Id);
                await AddAsync(new DriveFile { FolderId = folder.Id, ItemId = entry.Id, Name = entry.Name, ParentItemId = entry.ParentId!.Value, Title = folder.Name }, ct);
                _taken++;
            }
            else if (entry.Name != row.Name || entry.ParentId != row.ParentItemId)
            {
                await DirectoryChangedAsync(row, entry, refs, ct);
            }

            foreach (var next in Below(entry.Id))
            {
                level.Enqueue(next);
            }
        }
    }

    private async Task DirectoryChangedAsync(DriveFile row, DriveEntry entry, List<FolderRef> refs, CancellationToken ct)
    {
        var folder = await db.Folders.FirstAsync(f => f.Id == row.FolderId, ct);
        await db.Entry(folder).ReloadAsync(ct);
        if (entry.Name != row.Name && folder.Name == row.Title && !IsHidden(entry.Name))
        {
            folder.Name = entry.Name.Length > 120 ? entry.Name[..120] : entry.Name;
            row.Name = entry.Name;
            row.Title = folder.Name;
            _taken++;
        }

        if (entry.ParentId != row.ParentItemId && DirectoryItem(folder.ParentId) == row.ParentItemId && TryFolderOf(entry.ParentId, out var parent))
        {
            var inside = FolderTree.SelfAndDescendants(refs, folder.Id).ToHashSet();
            var height = inside.Max(id => DepthOf(refs, id)) - DepthOf(refs, folder.Id);
            if ((parent is null || !inside.Contains(parent.Value)) && DepthOf(refs, parent) + 1 + height <= FolderService.MaxDepth)
            {
                folder.ParentId = parent;
                row.ParentItemId = entry.ParentId!.Value;
                refs.RemoveAll(r => r.Id == folder.Id);
                refs.Add(new FolderRef(folder.Id, parent));
                _taken++;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static int DepthOf(List<FolderRef> refs, long? folderId)
    {
        var depth = 0;
        for (var at = folderId; at is { } id && depth < 100; at = refs.Where(r => r.Id == id).Select(r => r.ParentId).FirstOrDefault())
        {
            depth++;
        }

        return depth;
    }

    /// <summary>Folders whose directory is gone on the Drive go too, when nothing is in them any more; else the directory is made again.</summary>
    private async Task EmptyFoldersAsync(CancellationToken ct)
    {
        for (var again = true; again;)
        {
            again = false;
            foreach (var row in _files.Where(f => f.FolderId is not null && !_there.ContainsKey(f.ItemId)).ToList())
            {
                var folder = await db.Folders.FirstOrDefaultAsync(f => f.Id == row.FolderId, ct);
                if (folder is not null && (folder.Name != row.Title || await db.Notes.AnyAsync(n => n.FolderId == folder.Id, ct) || await db.Folders.AnyAsync(f => f.ParentId == folder.Id, ct)))
                {
                    continue;
                }

                if (folder is not null)
                {
                    await folderService.DeleteTreeAsync(folder);
                    _liveFolders.Remove(folder.Id);
                    _taken++;
                }

                await ForgetAsync(row, ct);
                again = true;
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------------ notes that come and go

    /// <summary>A file that came out of the trash of the Drive brings its note back, and a note that came out of MatNote's trash its file, with all its versions.</summary>
    private async Task ComeBackAsync(CancellationToken ct)
    {
        foreach (var file in _gone.ToList())
        {
            var note = await db.Notes.IgnoreQueryFilters().AsNoTracking().Where(n => n.Id == file.NoteId).Select(n => new { n.UpdateState, n.FolderId, n.Type }).FirstOrDefaultAsync(ct);
            var live = note is { UpdateState: not SoftEntity.Deleted };
            if (_there.TryGetValue(file.ItemId, out var entry))
            {
                if (note is null)
                {
                    await ForgetAsync(file, ct); // gone for good in MatNote: the file is a new one
                    continue;
                }

                if (!live)
                {
                    await noteService.RestoreAsync(file.NoteId!.Value, connection.PersonId);
                    if (TryFolderOf(entry.ParentId, out var folder) && await NoteAsync(file.NoteId.Value, ct) is { } restored && restored.FolderId != folder)
                    {
                        restored.FolderId = folder;
                        await db.SaveChangesAsync(ct);
                    }

                    _taken++;
                }

                await ActiveAsync(file, entry, ct);
            }
            else if (note is null)
            {
                await ForgetAsync(file, ct);
            }
            else if (live && Kinds.Contains(note.Type) && (connection.FolderId is null || note.FolderId == connection.FolderId || (note.FolderId is { } f && _liveFolders.Contains(f))))
            {
                if (await drive.GetAsync(file.ItemId, ct) is { IsFolder: false } there && await BackAsync(there, ct) is { } back)
                {
                    _there[back.Id] = back;
                    await ActiveAsync(file, back, ct);
                }
                else
                {
                    await ForgetAsync(file, ct); // gone for good on the Drive: it is made again
                }
            }
        }
    }

    private async Task<DriveEntry?> BackAsync(DriveEntry entry, CancellationToken ct)
    {
        if (!entry.IsTrashed)
        {
            return entry; // somewhere else on the Drive: it is put back into its place
        }

        try
        {
            return await drive.RestoreAsync(entry.Id, ct) is { IsTrashed: false } back ? back : null;
        }
        catch (DriveException ex) when (ex.Failure is DriveFailure.NotFound or DriveFailure.NameTaken or DriveFailure.Refused)
        {
            return null;
        }
    }

    private async Task ActiveAsync(DriveFile file, DriveEntry entry, CancellationToken ct)
    {
        file.IsGone = false;
        file.Name = entry.Name;
        file.ParentItemId = entry.ParentId ?? 0;
        _gone.Remove(file);
        _files.Add(file);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Files that are gone on the Drive (deleted, or moved out of the chosen folder): their notes go into the trash – unless somebody wrote in them since.</summary>
    private async Task LeftAsync(CancellationToken ct)
    {
        var leaving = new List<(DriveFile File, long Note)>();
        foreach (var file in _files.Where(f => f.NoteId is not null && !_there.ContainsKey(f.ItemId)).ToList())
        {
            if (await NoteAsync(file.NoteId!.Value, ct) is not { } note)
            {
                await IntoTrashAsync(file, ct);
            }
            else if (connection.RemakeFiles || note.Title != file.Title || await HashOfAsync(note, ct) != file.NoteHash)
            {
                if (note.Type == NoteType.Protected && file.IsReadable && await drive.GetAsync(file.ItemId, ct) is { } readable)
                {
                    await PurgeAsync(file, readable, ct); // in the trash already, by a run that was cut off or by the person
                }

                await ForgetAsync(file, ct); // it is made again
            }
            else
            {
                leaving.Add((file, note.Id));
            }
        }

        if (!connection.AllowNoteRemovals && IsMany(leaving.Count, _files.Count(f => f.NoteId is not null)))
        {
            throw new StopException(DriveProblem.ManyFilesGone, leaving.Count);
        }

        foreach (var (file, id) in leaving)
        {
            if (await NoteAsync(id, ct) is { } note)
            {
                await noteService.DeleteAsync(note);
                _taken++;
            }

            await IntoTrashAsync(file, ct);
        }
    }

    private static bool IsMany(int leaving, int known) => leaving > ManyRemovals || (leaving >= ManyOf && leaving * 2 > known);

    /// <summary>The note and the file are in the trash: the row stays as long as the note can come back.</summary>
    private async Task IntoTrashAsync(DriveFile file, CancellationToken ct)
    {
        if (!await db.Notes.IgnoreQueryFilters().AnyAsync(n => n.Id == file.NoteId && n.UpdateState == SoftEntity.Deleted, ct))
        {
            await ForgetAsync(file, ct);
            return;
        }

        file.IsGone = true;
        _files.Remove(file);
        _gone.Add(file);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Files of nobody in a directory of MatNote become notes.</summary>
    private async Task<bool> ArrivalsAsync(CancellationToken ct)
    {
        var arrivals = _there.Values
            .Where(e => !e.IsFolder && TypeOf(e.Name) is not null && e.Size <= MaxTextBytes && !IsOurs(e.Id) && !_own.Contains(e.Id) && _gone.All(g => g.ItemId != e.Id) && TryFolderOf(e.ParentId, out _))
            .OrderBy(e => PathThere(e), StringComparer.Ordinal).ToList();
        if (arrivals.Count > ManyArrivals && !connection.AllowArrivals)
        {
            throw new StopException(DriveProblem.ManyFilesNew, arrivals.Count);
        }

        var any = false;
        foreach (var entry in arrivals)
        {
            await StillWantedAsync(ct);
            if (await drive.ReadAsync(entry.Id, ct) is not { } bytes || TitleOf(entry.Name) is not { Length: > 0 } title)
            {
                continue;
            }

            TryFolderOf(entry.ParentId, out var folder);
            var note = new Note { OwnerId = connection.PersonId, CreateUserId = connection.PersonId, FolderId = folder, Title = title, Type = TypeOf(entry.Name)!.Value };
            if (note.Type == NoteType.Protected)
            {
                if (!ProtectedNotes.IsWellFormed(bytes))
                {
                    continue;
                }

                await noteService.SaveAsync(note, FileOf(bytes, title), null);
            }
            else if (TextOf(bytes) is { } text)
            {
                note.Content = text;
                await noteService.SaveAsync(note, null, null);
            }
            else
            {
                continue; // no text MatNote could give back as it was: it stays a file of the Drive
            }

            var file = new DriveFile { NoteId = note.Id, ItemId = entry.Id, Name = entry.Name, ParentItemId = entry.ParentId!.Value };
            Synced(file, note.Title, note.Type, note.UpdateDate, await HashOfAsync(note, ct), HashOf(bytes), AsWritten);
            await AddAsync(file, ct);
            _taken++;
            any = true;
        }

        return any;
    }

    private static FormFile FileOf(byte[] bytes, string title)
        => new(new MemoryStream(bytes), 0, bytes.Length, "Upload", title + ProtectedNotes.Extension) { Headers = new HeaderDictionary(), ContentType = ProtectedNotes.ContentType };

    // ------------------------------------------------------------------------------------------------------------------------ texts, names, places

    /// <summary>Files with another text than at the last sync.</summary>
    private async Task<bool> ContentsAsync(CancellationToken ct)
    {
        var any = false;
        foreach (var file in _files.Where(f => f.NoteId is not null).ToList())
        {
            if (!_there.TryGetValue(file.ItemId, out var entry) || entry.IsFolder || entry.Sha256 == file.Sha256)
            {
                continue;
            }

            var note = await NoteAsync(file.NoteId!.Value, ct);
            if (note is null)
            {
                if (connection.AllowOverwrite || !await noteService.RestoreAsync(file.NoteId.Value, connection.PersonId))
                {
                    continue; // the other direction puts the file into the trash, with this text
                }

                note = await NoteAsync(file.NoteId.Value, ct); // deleted in MatNote, but somebody wrote on the Drive: the note comes back with that
            }

            if (note is null || !Kinds.Contains(note.Type) || (note.Type == NoteType.Protected && file.IsReadable))
            {
                continue;
            }

            if (entry.Size > MaxTextBytes || await drive.ReadAsync(entry.Id, ct) is not { } bytes)
            {
                await ChangedAsync(file, entry.Size > MaxTextBytes, ct);
                continue;
            }

            any |= note.Type == NoteType.Protected ? await ProtectedChangedAsync(file, note, bytes, ct) : await TextChangedAsync(file, note, entry, bytes, ct);
        }

        return any;
    }

    private async Task<bool> TextChangedAsync(DriveFile file, Note note, DriveEntry entry, byte[] bytes, CancellationToken ct)
    {
        if (TextOf(bytes) is not { } raw)
        {
            return await ChangedAsync(file, true, ct);
        }

        // the links as they lead now, else as they led at the last sync: this file or the one it links to may have moved since it was written
        var text = NoteFileLinks.ToNote(note.Type, raw, PathThere(entry)!, NotesThere(), NoteOfAddress);
        var links = AsWritten;
        if (_before.TryGetValue(note.Id, out var old))
        {
            var before = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var (id, path) in _before)
            {
                before[FileNames.Key(path)] = id;
            }

            var led = NoteFileLinks.ToNote(note.Type, text, old, path => before.TryGetValue(FileNames.Key(path), out var id) ? id : null);
            if (led != text)
            {
                text = led;
                links = string.Empty; // they lead nowhere any more: the file is written again
            }
        }

        var writtenHere = await HashOfAsync(note, ct) != file.NoteHash;
        file.Sha256 = HashOf(bytes);
        file.IsChanged = false;
        if (writtenHere && text != note.Content)
        {
            // both wrote: the note keeps MatNote's text, the one of the file becomes a note of its own. The row goes with that note in one step, so it is never made twice.
            await noteService.SaveAsync(new Note
            {
                OwnerId = connection.PersonId,
                CreateUserId = connection.PersonId,
                FolderId = note.FolderId,
                Type = note.Type,
                Title = await ConflictTitleAsync(note, ct),
                Content = text,
            }, null, null);
            _conflicts++;
            return true;
        }

        file.NoteHash = HashOf(Encoding.UTF8.GetBytes(text));
        file.LinkStamp = links;
        if (text != note.Content)
        {
            note.Content = text;
            await noteService.SaveAsync(note, null, null);
            _taken++;
        }

        file.NoteDate = note.UpdateDate;
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<bool> ProtectedChangedAsync(DriveFile file, Note note, byte[] bytes, CancellationToken ct)
    {
        if (!ProtectedNotes.IsWellFormed(bytes))
        {
            return await ChangedAsync(file, true, ct);
        }

        var writtenHere = await HashOfAsync(note, ct) != file.NoteHash;
        file.Sha256 = HashOf(bytes);
        file.IsChanged = false;
        if (writtenHere && HashOf(bytes) != await HashOfAsync(note, ct))
        {
            var title = await ConflictTitleAsync(note, ct);
            await noteService.SaveAsync(new Note { OwnerId = connection.PersonId, CreateUserId = connection.PersonId, FolderId = note.FolderId, Title = title }, FileOf(bytes, title), null);
            _conflicts++;
            return false;
        }

        file.NoteHash = HashOf(bytes);
        await protectedNotes.SaveAsync(note, bytes, long.MaxValue);
        file.NoteDate = note.UpdateDate;
        await db.SaveChangesAsync(ct);
        _taken++;
        return false;
    }

    /// <summary>"Plan (Konflikt Drive)", as MatNote Desktop names its own.</summary>
    private async Task<string> ConflictTitleAsync(Note note, CancellationToken ct)
    {
        for (var n = 1; ; n++)
        {
            var end = n == 1 ? " (Konflikt Drive)" : $" (Konflikt Drive {n})";
            var title = (note.Title.Length + end.Length > NoteService.MaxTitleLength ? note.Title[..(NoteService.MaxTitleLength - end.Length)] : note.Title) + end;
            if (!await db.Notes.AnyAsync(x => x.OwnerId == connection.PersonId && x.FolderId == note.FolderId && x.Title == title, ct))
            {
                return title;
            }
        }
    }

    /// <summary>Files that were renamed or moved on the Drive, when the title or the folder was not changed in MatNote too.</summary>
    private async Task PlacesAsync(CancellationToken ct)
    {
        foreach (var file in _files.Where(f => f.NoteId is not null).ToList())
        {
            if (!_there.TryGetValue(file.ItemId, out var entry) || (entry.Name == file.Name && entry.ParentId == file.ParentItemId) || await NoteAsync(file.NoteId!.Value, ct) is not { } note)
            {
                continue;
            }

            var changed = false;
            if (entry.Name != file.Name && note.Title == file.Title && TypeOf(entry.Name) is { } type && (type == NoteType.Protected) == (note.Type == NoteType.Protected) && Kinds.Contains(note.Type))
            {
                var wanted = NameOf(new NoteRow(note.Id, note.FolderId, note.Title, type, note.UpdateDate));
                var title = TitleOf(entry.Name);
                if (!NoteFileTree.Fits(entry.Name, wanted, directory: false) && title.Length > 0)
                {
                    note.Title = title;
                    changed = true;
                }

                changed |= note.Type != type;
                note.Type = type;
                file.Name = entry.Name;
                file.Title = note.Title;
            }

            if (entry.ParentId != file.ParentItemId && DirectoryItem(note.FolderId) == file.ParentItemId && TryFolderOf(entry.ParentId, out var folder))
            {
                changed |= note.FolderId != folder;
                note.FolderId = folder;
                file.ParentItemId = entry.ParentId!.Value;
            }

            if (changed)
            {
                var inSync = file.NoteDate is { } date && Math.Abs((note.UpdateDate - date).Ticks) < TimeSpan.TicksPerMillisecond;
                await noteService.SaveAsync(note, null, null);
                file.NoteDate = inSync ? note.UpdateDate : file.NoteDate;
                _taken++;
            }

            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// New files are there: links that led nowhere may lead to them now, in what came and in what was there. Only a note that is in sync stays so; one somebody wrote in since
    /// goes to the Drive like every other.
    /// </summary>
    private async Task RelinkAsync(CancellationToken ct)
    {
        var notes = NotesThere();
        var ids = _files.Where(f => f.NoteId is not null && _there.ContainsKey(f.ItemId)).ToDictionary(f => f.NoteId!.Value);
        var linking = await db.Notes.AsNoTracking()
            .Where(n => n.OwnerId == connection.PersonId && (n.Type == NoteType.Markdown || n.Type == NoteType.PlainText) && n.Content.Contains("](")).Select(n => n.Id).ToListAsync(ct);
        foreach (var id in linking.Where(ids.ContainsKey))
        {
            var file = ids[id];
            if (PathThere(_there[file.ItemId]) is not { } path || await NoteAsync(id, ct) is not { } note)
            {
                continue;
            }

            var text = NoteFileLinks.ToNote(note.Type, note.Content, path, notes, NoteOfAddress);
            if (text == note.Content)
            {
                continue;
            }

            var inSync = HashOf(Encoding.UTF8.GetBytes(note.Content)) == file.NoteHash;
            note.Content = text;
            if (inSync)
            {
                file.NoteHash = HashOf(Encoding.UTF8.GetBytes(text));
                file.LinkStamp = AsWritten;
            }

            await noteService.SaveAsync(note, null, null);
            file.NoteDate = inSync ? note.UpdateDate : file.NoteDate;
            await db.SaveChangesAsync(ct);
        }
    }
}
