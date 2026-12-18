namespace MatNote.Services.Export;

/// <summary>What is on a Drive already (docs/DRIVE.md section 5): a name that is there stays when it still fits, and what is not MatNote's keeps its name.</summary>
/// <param name="Folders">The names the directories of the folders have.</param>
/// <param name="Notes">The names the files of the notes have.</param>
/// <param name="Foreign">The names in the directory of a folder (0: the top) that belong to somebody else.</param>
public sealed record TreeNames(IReadOnlyDictionary<long, string> Folders, IReadOnlyDictionary<long, string> Notes, ILookup<long, string> Foreign);

/// <summary>A note as the tree places it: its folder and the file name it would like to have (<see cref="NoteFileTree.FileNameOf"/>).</summary>
public sealed record TreeNote(long Id, long? FolderId, string FileName);

/// <summary>
/// Where every folder and note lies when notes are files (docs/DRIVE.md section 3): folders are directories, a note is a file named after its title. Titles and folder
/// names are free text in MatNote, so a name is made safe for every file system, and what would have the same name in one directory (compared without case) gets a
/// number: two notes "Plan" are <c>Plan.md</c> and <c>Plan (2).md</c>, two folders "A/B" and "A:B" are two directories. Pure: no database, no file.
/// </summary>
public sealed class NoteFileTree
{
    private readonly Dictionary<long, string> _folders = [];
    private readonly Dictionary<long, string> _notes = [];
    private readonly Dictionary<string, long> _byPath = new(StringComparer.Ordinal);

    private NoteFileTree()
    {
    }

    /// <summary>The names that are taken, for what lies beside the notes (attachments).</summary>
    internal HashSet<string> Used { get; } = [];

    /// <summary>
    /// Places <paramref name="folders"/> and <paramref name="notes"/> (in their order: the first one of a name gets it without a number). <paramref name="rootId"/> is the folder
    /// that is the top itself (it gets no directory), null when every folder without a parent is a directory at the top. A folder whose parent is not among them lies at the
    /// top, and so does a note whose folder is not. <paramref name="names"/> are the names that are there already: "Plan (2).md" does not become "Plan.md" when the other one goes.
    /// </summary>
    public static NoteFileTree Build(IReadOnlyList<ArchiveFolder> folders, long? rootId, IEnumerable<TreeNote> notes, TreeNames? names = null)
    {
        var tree = new NoteFileTree();
        tree.Reserve(string.Empty, names?.Foreign[0]);
        var known = folders.Select(f => f.Id).ToHashSet();
        var children = folders.Where(f => f.Id != rootId)
            .ToLookup(f => f.ParentId is { } parent && parent != rootId && known.Contains(parent) ? parent : 0);
        var waiting = new Queue<(long Parent, string Prefix)>([(0, string.Empty)]);
        while (waiting.TryDequeue(out var next))
        {
            foreach (var (folder, name, there) in children[next.Parent].OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Id)
                         .Select(f => (Folder: f, Name: FileNames.Safe(f.Name, "folder"), There: names?.Folders.GetValueOrDefault(f.Id))).OrderBy(f => Fits(f.There, f.Name, directory: true) ? 0 : 1))
            {
                var path = tree.Place(next.Prefix, name, there, directory: true);
                tree._folders[folder.Id] = path;
                tree.Reserve(path + "/", names?.Foreign[folder.Id]);
                waiting.Enqueue((folder.Id, path + "/"));
            }
        }

        foreach (var (note, name, there) in notes.Select(n => (Note: n, Name: FileNames.Safe(n.FileName), There: names?.Notes.GetValueOrDefault(n.Id)))
                     .OrderBy(n => Fits(n.There, n.Name, directory: false) ? 0 : 1))
        {
            var directory = tree.DirectoryOf(note.FolderId);
            var path = tree.Place(directory.Length == 0 ? string.Empty : directory + "/", name, there, directory: false);
            tree._notes[note.Id] = path;
            tree._byPath[FileNames.Key(path)] = note.Id;
        }

        return tree;
    }

    /// <summary>Whether <paramref name="there"/> is the name <paramref name="name"/> itself or that name with a number.</summary>
    internal static bool Fits(string? there, string name, bool directory)
    {
        if (there is null)
        {
            return false;
        }

        var ext = directory ? string.Empty : Path.GetExtension(name);
        var stem = name[..(name.Length - ext.Length)];
        return there == name
               || (there.Length > name.Length + 3 && there.StartsWith(stem + " (", StringComparison.Ordinal) && there.EndsWith(")" + ext, StringComparison.Ordinal)
                   && there[(stem.Length + 2)..^(ext.Length + 1)].All(char.IsAsciiDigit));
    }

    private string Place(string prefix, string name, string? there, bool directory)
        => Fits(there, name, directory) && Used.Add(FileNames.Key(prefix + there)) ? prefix + there : FileNames.UniqueIn(prefix, name, Used, directory);

    private void Reserve(string prefix, IEnumerable<string>? names)
    {
        foreach (var name in names ?? [])
        {
            Used.Add(FileNames.Key(prefix + name));
        }
    }

    /// <summary>The directory of a folder ("Prompts/Building blocks"), empty for the top and for a folder the tree does not have.</summary>
    public string DirectoryOf(long? folderId) => folderId is { } id ? _folders.GetValueOrDefault(id, string.Empty) : string.Empty;

    /// <summary>The file of a note ("Prompts/Code review.md"), or null when the tree does not have it.</summary>
    public string? PathOf(long noteId) => _notes.GetValueOrDefault(noteId);

    /// <summary>The note whose file this is (compared without case), or null.</summary>
    public long? NoteAt(string path) => _byPath.TryGetValue(FileNames.Key(path), out var id) ? id : null;

    /// <summary>The file name a note would like to have: its title with the extension of its type, a file note the name of its file.</summary>
    public static string FileNameOf(Data.Note note) => NoteDocs.IsText(note.Type)
        ? FileNames.Safe(note.Title) + note.Type switch { Data.NoteType.RichText => ".html", Data.NoteType.Markdown => ".md", _ => ".txt" }
        : string.IsNullOrWhiteSpace(note.FileName) ? note.Title : note.FileName;
}
