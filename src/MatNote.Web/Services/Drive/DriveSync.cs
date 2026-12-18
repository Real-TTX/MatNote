using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MatNote.Data;
using MatNote.Services.Export;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services.Drive;

/// <summary>What a run did (for the log: numbers only): files made, written, moved and removed, changes of the Drive taken over, conflict copies, files MatNote cannot read.</summary>
public sealed record DriveSyncResult(int Created, int Written, int Moved, int Removed, int Taken, int Conflicts, int Unreadable);

/// <summary>
/// Keeps the notes of one person and the files in the folder of their Drive they chose the same (docs/DRIVE.md section 5). Every round first takes over what changed on the
/// Drive (<c>DriveSync.Incoming.cs</c>), then writes what changed in MatNote (this file). A run compares what should
/// be there (<see cref="NoteFileTree"/>, <see cref="NoteFileLinks"/>) with what is there and does what is missing; every step is written down at once, so a run that
/// was cut off goes on where it was, and a run without a change does nothing. What is no note is never touched: such a file keeps its name, and a directory goes only when
/// it is empty.
/// </summary>
public sealed partial class DriveSync(NoteDb db, IDriveClient drive, DriveConnection connection, NoteService noteService, ProtectedNotes protectedNotes, FolderService folderService)
{
    /// <summary>More files than this, or more than half of at least <see cref="ManyOf"/>, never go at once without asking.</summary>
    public const int ManyRemovals = 20;

    public const int ManyOf = 5;

    /// <summary>How often a run may start over because a name turned out to be taken.</summary>
    private const int MaxRounds = 200;

    private static readonly NoteType[] Kinds = [NoteType.Markdown, NoteType.PlainText, NoteType.Protected];

    /// <summary>Names (as keys, per folder of the tree) that turned out to be somebody else's.</summary>
    private readonly HashSet<(long Folder, string Key)> _blocked = [];

    /// <summary>What is on the Drive: everything in MatNote's directories, and MatNote's items wherever they are.</summary>
    private Dictionary<long, DriveEntry> _there = [];
    private List<DriveFile> _files = [];

    /// <summary>The rows of notes that are in the trash on both sides.</summary>
    private List<DriveFile> _gone = [];

    /// <summary>Files MatNote made whose row does not name them yet.</summary>
    private readonly HashSet<long> _own = [];

    /// <summary>The folders of MatNote that are directories.</summary>
    private HashSet<long> _liveFolders = [];
    private int _created, _written, _moved, _removed, _taken, _conflicts;

    private sealed record NoteRow(long Id, long? FolderId, string Title, NoteType Type, DateTime UpdateDate);

    /// <summary>Where a note goes: its path in the tree, its name, the folder of the tree (0: the top) and the directory on the Drive.</summary>
    private sealed record Place(string Path, string Name, long Folder, long Parent);

    /// <summary>The run stops: the person has to decide (a problem), or ended the connection meanwhile (none).</summary>
    private sealed class StopException(DriveProblem problem, int count = 0) : Exception
    {
        public DriveProblem Problem { get; } = problem;

        public int Count { get; } = count;
    }

    /// <summary>The run. A <see cref="DriveException"/> goes to the caller (it tries again later); a question to the person is written into the connection.</summary>
    public async Task<DriveSyncResult> RunAsync(CancellationToken ct)
    {
        var rows = await db.DriveFiles.Where(f => f.ConnectionId == connection.Id).ToListAsync(ct);
        (_files, _gone) = (rows.FindAll(f => !f.IsGone), rows.FindAll(f => f.IsGone));
        try
        {
            if (connection.State == DriveState.Leaving)
            {
                await LeaveAsync(ct);
                return Result();
            }

            // what changes while this runs is newer than this and comes with the next run
            var until = await NewestAsync(db, connection.PersonId, ct);
            for (var round = 1; await RoundAsync(ct); round++)
            {
                if (round == MaxRounds)
                {
                    throw new DriveException(DriveFailure.Unreachable, "The folder on the Drive does not come to rest.");
                }
            }

            connection.SyncedDate = until;
            connection.LastSyncDate = DateTime.UtcNow;
            connection.AllowRemovals = false;
            connection.AllowOverwrite = false;
            connection.AllowNoteRemovals = false;
            connection.RemakeFiles = false;
            connection.AllowArrivals = false;
        }
        catch (StopException stop) when (stop.Problem != DriveProblem.None)
        {
            connection.State = DriveState.Stopped;
            connection.Problem = stop.Problem;
            connection.ProblemCount = stop.Count;
        }
        catch (StopException)
        {
            return Result(); // paused or disconnected meanwhile: what was done is written down
        }

        await db.SaveChangesAsync(ct);
        return Result();
    }

    /// <summary>The newest change of the person's notes and folders, the deleted ones too.</summary>
    public static async Task<DateTime> NewestAsync(NoteDb db, long personId, CancellationToken ct)
    {
        var note = await db.Notes.IgnoreQueryFilters().Where(n => n.OwnerId == personId).MaxAsync(n => (DateTime?)n.UpdateDate, ct);
        var folder = await db.Folders.IgnoreQueryFilters().Where(f => f.OwnerId == personId).MaxAsync(f => (DateTime?)f.UpdateDate, ct);
        return new[] { note, folder }.Max() ?? DateTime.UnixEpoch;
    }

    private DriveSyncResult Result() => new(_created, _written, _moved, _removed, _taken, _conflicts, _files.Count(f => f.IsChanged));

    // ------------------------------------------------------------------------------------------------------------------------ one round

    /// <summary>Compares and does what is missing; true when it has to look again (a name was taken, a folder that was there already was taken over).</summary>
    private async Task<bool> RoundAsync(CancellationToken ct)
    {
        await StillWantedAsync(ct);
        if (await drive.GetAsync(connection.RootItemId, ct) is not { IsFolder: true, IsTrashed: false })
        {
            throw new StopException(DriveProblem.FolderGone);
        }

        await LookAsync(ct);
        await PendingAsync(ct);
        await IncomingAsync(ct);

        var folders = await FoldersAsync(ct);
        var inScope = _liveFolders;
        var notes = await NotesAsync(folders, ct);

        // nothing goes before the person agreed, when it is a lot
        var wanted = notes.Select(n => n.Id).ToHashSet();
        var gone = _files.Where(f => f.NoteId is { } id && !wanted.Contains(id)).ToList();
        var known = _files.Count(f => f.NoteId is not null);
        if (!connection.AllowRemovals && IsMany(gone.Count, known))
        {
            throw new StopException(DriveProblem.ManyRemovals, gone.Count);
        }

        foreach (var file in gone)
        {
            await RemoveAsync(file, ct);
        }

        var tree = Build(folders, notes);
        foreach (var folder in folders.OrderBy(f => tree.DirectoryOf(f.Id).Count(c => c == '/')))
        {
            if (await FolderAsync(folder, tree, ct))
            {
                return true; // what is in a folder that was taken over, or another name for this one, changes the tree
            }
        }

        var links = await LinksAsync(ct);
        var again = false;
        var done = 0;
        foreach (var note in notes)
        {
            if (++done % 20 == 0)
            {
                await StillWantedAsync(ct);
            }

            again |= await NoteAsync(note, tree, links[note.Id], ct);
        }

        if (!again)
        {
            foreach (var file in _files.Where(f => f.FolderId is { } id && !inScope.Contains(id)).OrderByDescending(Depth).ToList())
            {
                await RemoveDirectoryAsync(file, ct);
            }
        }

        return again;
    }

    /// <summary>The folders that are directories: all of the person, or those below the connected one.</summary>
    private async Task<List<ArchiveFolder>> FoldersAsync(CancellationToken ct)
    {
        var all = await db.Folders.AsNoTracking().Where(f => f.OwnerId == connection.PersonId).Select(f => new ArchiveFolder(f.Id, f.ParentId, f.Name, f.Color)).ToListAsync(ct);
        if (connection.FolderId is not { } root)
        {
            _liveFolders = [.. all.Select(f => f.Id)];
            return all;
        }

        if (all.All(f => f.Id != root))
        {
            throw new StopException(DriveProblem.NoteFolderGone);
        }

        var inside = FolderTree.SelfAndDescendants([.. all.Select(f => new FolderRef(f.Id, f.ParentId))], root).ToHashSet();
        var below = all.Where(f => f.Id != root && inside.Contains(f.Id)).ToList();
        _liveFolders = [.. below.Select(f => f.Id)];
        return below;
    }

    /// <summary>The notes that are files.</summary>
    private async Task<List<NoteRow>> NotesAsync(List<ArchiveFolder> folders, CancellationToken ct)
    {
        var inScope = folders.Select(f => f.Id).ToHashSet();
        return [.. (await db.Notes.AsNoTracking().Where(n => n.OwnerId == connection.PersonId && Kinds.Contains(n.Type))
                .OrderBy(n => n.Title).ThenBy(n => n.Id)
                .Select(n => new NoteRow(n.Id, n.FolderId, n.Title, n.Type, n.UpdateDate)).ToListAsync(ct))
            .Where(n => connection.FolderId is null || n.FolderId == connection.FolderId || (n.FolderId is { } f && inScope.Contains(f)))];
    }

    /// <summary>Everything below the chosen folder, without what is hidden. An item of MatNote that is not there is missing: in the trash, gone, or moved out of the folder.</summary>
    private async Task LookAsync(CancellationToken ct)
    {
        _there = [];
        var directories = new Queue<long>([connection.RootItemId]);
        var looked = new HashSet<long>();
        async Task WalkAsync()
        {
            while (directories.TryDequeue(out var directory))
            {
                if (!looked.Add(directory))
                {
                    continue;
                }

                if (looked.Count > MaxDirectories)
                {
                    throw new StopException(DriveProblem.TooManyDirectories, MaxDirectories);
                }

                foreach (var entry in await drive.ListAsync(directory, ct) ?? [])
                {
                    if (!IsHidden(entry.Name) || IsOurs(entry.Id))
                    {
                        _there[entry.Id] = entry;
                        if (entry.IsFolder)
                        {
                            directories.Enqueue(entry.Id);
                        }
                    }
                }
            }
        }

        await WalkAsync();

        // an item that was moved while this looked around is in neither place: asked by itself before it counts as missing
        foreach (var file in _files.Where(f => f.ItemId > 0 && !_there.ContainsKey(f.ItemId)).ToList())
        {
            if (!_there.ContainsKey(file.ItemId) && await drive.GetAsync(file.ItemId, ct) is { IsTrashed: false, ParentId: { } parent } moved && looked.Contains(parent))
            {
                _there[moved.Id] = moved;
                if (moved.IsFolder)
                {
                    directories.Enqueue(moved.Id);
                    await WalkAsync();
                }
            }
        }
    }

    /// <summary>What a run that was cut off had begun to write: done, or not.</summary>
    private async Task PendingAsync(CancellationToken ct)
    {
        foreach (var file in _files.Where(f => f.PendingSha256.Length > 0).ToList())
        {
            if (file.ItemId > 0)
            {
                // written: the rest of the row stays as it was, so the note counts as changed since and is compared once more
                if (_there.TryGetValue(file.ItemId, out var entry) && entry.Sha256 == file.PendingSha256)
                {
                    file.Sha256 = file.PendingSha256;
                }

                else if (file.IsReadable && _there.Values.FirstOrDefault(e => !e.IsFolder && e.Sha256 == file.PendingSha256 && TypeOf(e.Name) == NoteType.Protected && !IsOurs(e.Id)) is { } secret)
                {
                    _own.Add(secret.Id); // the protected file of a note whose readable one still has to go
                }

                file.PendingSha256 = string.Empty;
            }
            else if (_there.Values.FirstOrDefault(e => !e.IsFolder && e.ParentId == file.ParentItemId && e.Name == file.Name && e.Sha256 == file.PendingSha256 && !IsOurs(e.Id)) is { } made)
            {
                file.ItemId = made.Id;
                file.Sha256 = file.PendingSha256;
                file.NoteHash = "?"; // compared once more with the note
                file.PendingSha256 = string.Empty;
            }
            else
            {
                db.DriveFiles.Remove(file);
                _files.Remove(file);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private NoteFileTree Build(List<ArchiveFolder> folders, List<NoteRow> notes)
    {
        var mine = _files.Select(f => f.ItemId).ToHashSet();
        var directories = _files.Where(f => f.FolderId is not null).ToDictionary(f => f.ItemId, f => f.FolderId!.Value);
        directories[connection.RootItemId] = 0;
        var placedFolders = _files.Where(f => f.FolderId is not null).ToDictionary(f => f.FolderId!.Value);
        var placedNotes = _files.Where(f => f.NoteId is not null).ToDictionary(f => f.NoteId!.Value);

        // a name stays as long as the title does, however it came about (a number, a name given on the Drive that MatNote would spell in another way)
        var folderNames = folders.Where(f => placedFolders.TryGetValue(f.Id, out var row) && (row.Title == f.Name || NoteFileTree.Fits(row.Name, FileNames.Safe(f.Name, "folder"), directory: true)))
            .ToDictionary(f => f.Id, f => placedFolders[f.Id].Name);
        var noteNames = notes.Where(n => placedNotes.TryGetValue(n.Id, out var row)
                && ((row.Title == n.Title && TypeOf(row.Name) == n.Type) || NoteFileTree.Fits(row.Name, NameOf(n), directory: false)))
            .ToDictionary(n => n.Id, n => placedNotes[n.Id].Name);

        // a name of somebody else is taken – unless the item may turn out to be the note or folder itself (a run that was cut off, a Drive that is connected again)
        var newFolders = folders.Where(f => !placedFolders.ContainsKey(f.Id)).Select(f => FileNames.Key(FileNames.Safe(f.Name, "folder"))).ToHashSet();
        var newNotes = notes.Where(n => !placedNotes.ContainsKey(n.Id)).Select(NameOf).ToList();
        var foreign = _there.Values
            .Where(e => !mine.Contains(e.Id) && !_own.Contains(e.Id) && e.ParentId is { } parent && directories.ContainsKey(parent))
            .Where(e => e.IsFolder ? !newFolders.Contains(FileNames.Key(e.Name)) : !newNotes.Any(n => NoteFileTree.Fits(e.Name, n, directory: false)))
            .Select(e => (Folder: directories[e.ParentId!.Value], e.Name))
            .Concat(_blocked.Select(b => (b.Folder, Name: b.Key)))
            .ToLookup(x => x.Folder, x => x.Name);
        return NoteFileTree.Build(folders, connection.FolderId, notes.Select(n => new TreeNote(n.Id, n.FolderId, NameOf(n))), new TreeNames(folderNames, noteNames, foreign));
    }

    private static string NameOf(NoteRow note)
        => FileNames.Safe(FileNames.Safe(note.Title) + note.Type switch { NoteType.Markdown => ".md", NoteType.Protected => ProtectedNotes.Extension, _ => ".txt" });

    // ------------------------------------------------------------------------------------------------------------------------ folders

    private async Task<bool> FolderAsync(ArchiveFolder folder, NoteFileTree tree, CancellationToken ct)
    {
        var path = tree.DirectoryOf(folder.Id);
        var place = new Place(path, LastOf(path), KeyOf(folder.ParentId), DirectoryItem(folder.ParentId));
        var file = _files.FirstOrDefault(f => f.FolderId == folder.Id);
        if (file is not null && _there.TryGetValue(file.ItemId, out var entry))
        {
            return !await PutAsync(file, entry, place, folder.Name, ct);
        }

        if (file is not null)
        {
            await ForgetAsync(file, ct); // deleted on the Drive, but something is still in it: it is made again
        }

        if (await OtherAtAsync(place, ct) is { } other)
        {
            if (!other.IsFolder)
            {
                return Block(place);
            }

            await AddAsync(new DriveFile { FolderId = folder.Id, ItemId = other.Id, Name = other.Name, ParentItemId = place.Parent, Title = folder.Name }, ct);
            return true; // a folder that was there already: look what is in it
        }

        try
        {
            var made = await drive.CreateFolderAsync(place.Parent, place.Name, ct);
            _there[made.Id] = made;
            _created++;
            await AddAsync(new DriveFile { FolderId = folder.Id, ItemId = made.Id, Name = made.Name, ParentItemId = place.Parent, Title = folder.Name }, ct);
            return false;
        }
        catch (DriveException ex) when (ex.Failure == DriveFailure.NameTaken)
        {
            return Block(place);
        }
    }

    /// <summary>A directory whose folder is gone goes when nothing is in it; with files of somebody else it stays and is no longer MatNote's.</summary>
    private async Task RemoveDirectoryAsync(DriveFile file, CancellationToken ct)
    {
        if (_there.Remove(file.ItemId) && await drive.ListAsync(file.ItemId, ct) is { Count: 0 })
        {
            await GoneAsync(() => drive.TrashAsync(file.ItemId, ct));
            _removed++;
        }

        await ForgetAsync(file, ct);
    }

    private int Depth(DriveFile file)
    {
        var depth = 0;
        for (var at = _there.GetValueOrDefault(file.ItemId); at?.ParentId is { } parent && depth < 100; at = _there.GetValueOrDefault(parent))
        {
            depth++;
        }

        return depth;
    }

    // ------------------------------------------------------------------------------------------------------------------------ notes

    private async Task<bool> NoteAsync(NoteRow note, NoteFileTree tree, IEnumerable<long> targets, CancellationToken ct)
    {
        var path = tree.PathOf(note.Id)!;
        var place = new Place(path, LastOf(path), KeyOf(note.FolderId), DirectoryItem(note.FolderId));
        var links = note.Type == NoteType.Protected ? string.Empty : LinkStamp(path, targets, tree.PathOf);
        var file = _files.FirstOrDefault(f => f.NoteId == note.Id);
        if (file is null || !_there.TryGetValue(file.ItemId, out var entry))
        {
            if (file is not null)
            {
                await ForgetAsync(file, ct); // gone in this moment: it is made again
            }

            var (content, noteHash) = await RenderAsync(note, path, tree, ct);
            file = new DriveFile { NoteId = note.Id, ItemId = -note.Id, Name = place.Name, ParentItemId = place.Parent, Title = note.Title, PendingSha256 = HashOf(content), IsReadable = note.Type != NoteType.Protected };
            await AddAsync(file, ct);
            if (await MakeAsync(place, content, ct) is not { } made)
            {
                await ForgetAsync(file, ct);
                return true;
            }

            file.ItemId = made.Id;
            file.Name = made.Name;
            Synced(file, note.Title, note.Type, note.UpdateDate, noteHash, HashOf(content), links);
            await db.SaveChangesAsync(ct);
            return false;
        }

        if (note.Type == NoteType.Protected && file.IsReadable)
        {
            return await ProtectAsync(note, file, entry, place, await RenderAsync(note, path, tree, ct), ct);
        }

        if (!await PutAsync(file, entry, place, note.Title, ct))
        {
            return true;
        }

        entry = _there[file.ItemId];
        var changedThere = entry.Sha256 != file.Sha256;
        var sameLinks = file.LinkStamp == links;
        if (file.NoteDate == note.UpdateDate && sameLinks && !(changedThere && connection.AllowOverwrite))
        {
            file.IsChanged = changedThere;
            await db.SaveChangesAsync(ct);
            return false;
        }

        var (bytes, writtenHash) = await RenderAsync(note, path, tree, ct);
        if (file.NoteHash == writtenHash && sameLinks && !changedThere)
        {
            // saved, but not the text (a favourite, a tag): a file somebody spelled in their own way stays as it is
            Synced(file, note.Title, note.Type, note.UpdateDate, writtenHash, file.Sha256, links);
            await db.SaveChangesAsync(ct);
            return false;
        }

        var hash = HashOf(bytes);
        if (entry.Sha256 != hash)
        {
            if (changedThere && !connection.AllowOverwrite)
            {
                return await ChangedAsync(file, true, ct);
            }

            file.PendingSha256 = hash;
            await db.SaveChangesAsync(ct);
            try
            {
                _there[entry.Id] = await drive.WriteAsync(entry.Id, entry.ETag ?? string.Empty, bytes, ct);
                _written++;
            }
            catch (DriveException ex) when (ex.Failure == DriveFailure.Changed)
            {
                return true; // written there in this moment: the next round takes it over
            }
        }

        Synced(file, note.Title, note.Type, note.UpdateDate, writtenHash, hash, links);
        await db.SaveChangesAsync(ct);
        return false;
    }

    /// <summary>
    /// The note got a password: the encrypted file is made, then the readable one goes for good with all its versions (docs/DRIVE.md section 5, rule 4). When somebody
    /// changed the readable one on the Drive it goes only into the trash: that text is nowhere else.
    /// </summary>
    private async Task<bool> ProtectAsync(NoteRow note, DriveFile file, DriveEntry readable, Place place, (byte[] Bytes, string NoteHash) content, CancellationToken ct)
    {
        file.PendingSha256 = HashOf(content.Bytes);
        await db.SaveChangesAsync(ct);
        if (await MakeAsync(place, content.Bytes, ct) is not { } made)
        {
            return true;
        }

        // the row names the readable file until that is gone: a run that is cut off here finds both and goes on
        await GoneAsync(() => drive.TrashAsync(readable.Id, ct));
        await PurgeAsync(file, readable with { IsTrashed = true }, ct);

        _there.Remove(readable.Id);
        _removed++;
        file.ItemId = made.Id;
        file.Name = made.Name;
        file.ParentItemId = place.Parent;
        Synced(file, note.Title, note.Type, note.UpdateDate, content.NoteHash, HashOf(content.Bytes), string.Empty);
        await db.SaveChangesAsync(ct);
        return false;
    }

    /// <summary>The readable file of a note that has a password by now goes for good from the trash of the Drive, when nobody wrote in it there.</summary>
    private async Task PurgeAsync(DriveFile file, DriveEntry readable, CancellationToken ct)
    {
        if (readable is { IsTrashed: true, IsFolder: false } && readable.Sha256 == file.Sha256)
        {
            await GoneAsync(() => drive.DeleteAsync(readable.Id, ct));
        }
    }

    /// <summary>A new file at its place, or the one that is there already with exactly this content; null when the name belongs to somebody else.</summary>
    private async Task<DriveEntry?> MakeAsync(Place place, byte[] content, CancellationToken ct)
    {
        if (await OtherAtAsync(place, ct) is { } other)
        {
            if (!other.IsFolder && other.Sha256 == HashOf(content))
            {
                return other;
            }

            Block(place);
            return null;
        }

        try
        {
            var made = await drive.CreateFileAsync(place.Parent, place.Name, content, ct);
            _there[made.Id] = made;
            _created++;
            return made;
        }
        catch (DriveException ex) when (ex.Failure == DriveFailure.NameTaken)
        {
            Block(place);
            return null;
        }
    }

    private async Task<bool> ChangedAsync(DriveFile file, bool changed, CancellationToken ct)
    {
        if (file.IsChanged != changed)
        {
            file.IsChanged = changed;
            await db.SaveChangesAsync(ct);
        }

        return false;
    }

    /// <summary>The note and its file say the same: what the next run compares both with.</summary>
    private static void Synced(DriveFile file, string title, NoteType type, DateTime date, string noteHash, string sha256, string links)
    {
        file.Title = title;
        file.NoteDate = date;
        file.NoteHash = noteHash;
        file.Sha256 = sha256;
        file.PendingSha256 = string.Empty;
        file.LinkStamp = links;
        file.IsReadable = type != NoteType.Protected;
        file.IsChanged = false;
    }

    /// <summary>The bytes of the file of a note at a path, and the hash of what the note says (<see cref="DriveFile.NoteHash"/>).</summary>
    private async Task<(byte[] Bytes, string NoteHash)> RenderAsync(NoteRow note, string path, NoteFileTree tree, CancellationToken ct)
    {
        if (note.Type == NoteType.Protected)
        {
            var bytes = await BytesOfAsync(note.Id, ct);
            return (bytes, HashOf(bytes));
        }

        // the type once more: a note that gets its password in this moment has no text any more, and an empty file would be wrong
        var now = await db.Notes.AsNoTracking().Where(n => n.Id == note.Id).Select(n => new { n.Type, n.Content }).FirstOrDefaultAsync(ct);
        if (now?.Type != note.Type)
        {
            throw new DriveException(DriveFailure.Unreachable, "A note changed its type while it was written.");
        }

        return (Encoding.UTF8.GetBytes(NoteFileLinks.ToFile(note.Type, now.Content, path, tree.PathOf, AddressOf)), HashOf(Encoding.UTF8.GetBytes(now.Content)));
    }

    private string? AddressOf(long noteId) => connection.NoteAddress.Length == 0 ? null : connection.NoteAddress + noteId.ToString(CultureInfo.InvariantCulture);

    /// <summary>What the links of a note lead to now; it changes when a linked note gets another path, so its file is written again.</summary>
    private static string LinkStamp(string path, IEnumerable<long> targets, Func<long, string?> pathOf)
    {
        var text = string.Join('\n', targets.Order().Select(id => $"{id} {(pathOf(id) is { } target ? NoteFileLinks.Relative(path, target) : "-")}"));
        return text.Length == 0 ? string.Empty : HashOf(Encoding.UTF8.GetBytes(text));
    }

    private async Task RemoveAsync(DriveFile file, CancellationToken ct)
    {
        if (_there.Remove(file.ItemId))
        {
            await GoneAsync(() => drive.TrashAsync(file.ItemId, ct));
            _removed++;
        }

        await IntoTrashAsync(file, ct);
    }

    // ------------------------------------------------------------------------------------------------------------------------ places

    /// <summary>Gives an item its directory and name; false when the name is taken by somebody else (then the tree is made again without it).</summary>
    private async Task<bool> PutAsync(DriveFile file, DriveEntry entry, Place place, string title, CancellationToken ct)
    {
        if (entry.ParentId != place.Parent || entry.Name != place.Name)
        {
            if (await OtherAtAsync(place, ct, entry.Id) is not null)
            {
                return !Block(place);
            }

            try
            {
                if (entry.ParentId != place.Parent)
                {
                    if (entry.Name != place.Name)
                    {
                        entry = _there[entry.Id] = await drive.RenameAsync(entry.Id, Aside(entry.Id), ct); // its old name may be taken there, its new one here
                    }

                    entry = _there[entry.Id] = await drive.MoveAsync(entry.Id, place.Parent, ct);
                }

                if (entry.Name != place.Name)
                {
                    entry = _there[entry.Id] = await drive.RenameAsync(entry.Id, place.Name, ct);
                }
            }
            catch (DriveException ex) when (ex.Failure == DriveFailure.NameTaken)
            {
                return !Block(place);
            }

            _moved++;
        }

        file.Name = entry.Name;
        file.ParentItemId = place.Parent;
        file.Title = title;
        await db.SaveChangesAsync(ct); // writes only when something is different
        return true;
    }

    /// <summary>Who has the name at a place, when it is not MatNote's. An item of MatNote steps aside (two names that change places): it gets its own name in its turn.</summary>
    private async Task<DriveEntry?> OtherAtAsync(Place place, CancellationToken ct, long self = 0)
    {
        var key = FileNames.Key(place.Name);
        if (_there.Values.FirstOrDefault(e => e.ParentId == place.Parent && e.Id != self && FileNames.Key(e.Name) == key) is not { } entry)
        {
            return null;
        }

        if (_files.FirstOrDefault(f => f.ItemId == entry.Id) is not { } ours)
        {
            return entry;
        }

        _there[entry.Id] = await drive.RenameAsync(entry.Id, Aside(entry.Id), ct);
        ours.Name = Aside(entry.Id);
        await db.SaveChangesAsync(ct);
        return null;
    }

    private static string Aside(long itemId) => "~matnote-" + itemId.ToString(CultureInfo.InvariantCulture);

    private bool Block(Place place)
    {
        _blocked.Add((place.Folder, FileNames.Key(place.Name)));
        return true;
    }

    /// <summary>The folder of the tree something lies in: 0 is the top.</summary>
    private long KeyOf(long? folderId) => folderId is { } id && _files.Any(f => f.FolderId == id) ? id : 0;

    private long DirectoryItem(long? folderId) => _files.FirstOrDefault(f => f.FolderId is { } id && id == folderId)?.ItemId ?? connection.RootItemId;

    private static string LastOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string HashOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    // ------------------------------------------------------------------------------------------------------------------------ leaving

    /// <summary>The person disconnects and wants the files gone: MatNote's go into the trash of the Drive, the directories when they are empty, the chosen folder too.</summary>
    private async Task LeaveAsync(CancellationToken ct)
    {
        await LookAsync(ct);
        foreach (var file in _files.Where(f => f.NoteId is not null).ToList())
        {
            await RemoveAsync(file, ct);
        }

        foreach (var file in _files.OrderByDescending(Depth).ToList())
        {
            await RemoveDirectoryAsync(file, ct);
        }

        if (await drive.GetAsync(connection.RootItemId, ct) is { IsTrashed: false } && await drive.ListAsync(connection.RootItemId, ct) is { Count: 0 })
        {
            await GoneAsync(() => drive.TrashAsync(connection.RootItemId, ct));
        }
    }

    private static async Task GoneAsync(Func<Task> remove)
    {
        try
        {
            await remove();
        }
        catch (DriveException ex) when (ex.Failure == DriveFailure.NotFound)
        {
            // gone already
        }
    }

    private async Task AddAsync(DriveFile file, CancellationToken ct)
    {
        file.ConnectionId = connection.Id;
        db.DriveFiles.Add(file);
        _files.Add(file);
        await db.SaveChangesAsync(ct);
    }

    private async Task ForgetAsync(DriveFile file, CancellationToken ct)
    {
        db.DriveFiles.Remove(file);
        _files.Remove(file);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The person may pause or disconnect while this runs.</summary>
    private async Task StillWantedAsync(CancellationToken ct)
    {
        if (await db.DriveConnections.AsNoTracking().Where(c => c.Id == connection.Id).Select(c => (DriveState?)c.State).FirstOrDefaultAsync(ct) != DriveState.Active)
        {
            throw new StopException(DriveProblem.None);
        }
    }
}
