using System.Security.Cryptography;
using System.Text;
using MatNote.Data;
using MatNote.Services.Drive;
using MatNote.Services.Export;

namespace MatNote.Tests.Product;

/// <summary>
/// A Drive in memory with the rules of MatDrive the sync relies on: ids that stay, a name once per folder (without case), versions with an ETag, a trash, and deleting for
/// good only from there. <see cref="Fail"/> breaks a call before or after it did its work, as a connection does.
/// </summary>
internal sealed class FakeDrive : IDriveClient, IDriveClients
{
    public sealed class Node
    {
        public long Id { get; init; }

        public long? ParentId { get; set; }

        public bool IsFolder { get; init; }

        public string Name { get; set; } = string.Empty;

        public bool IsTrashed { get; set; }

        public List<byte[]> Versions { get; } = [];

        public string Text => Encoding.UTF8.GetString(Versions[^1]);
    }

    private long _next = 100;

    public Dictionary<long, Node> Nodes { get; } = [];

    /// <summary>The calls that changed something.</summary>
    public int Writes { get; private set; }

    /// <summary>The ids of what changed, in their order: the feed. A cursor is a place in it.</summary>
    public List<long> Log { get; } = [];

    /// <summary>Asked at every changing call, before and after its work: an exception to break it there.</summary>
    public Func<bool, Exception?>? Fail { get; set; }

    /// <summary>What every call answers with instead (no answer, signed out, full).</summary>
    public DriveFailure? Down { get; set; }

    public IDriveClient Create(DriveConnection connection, string secret) => this;

    // ---- the person on the Drive -------------------------------------------------------------------------------------------------

    public Node Add(long? parent, string name, string? text) => Add(parent, name, text is null ? null : Encoding.UTF8.GetBytes(text));

    private Node Add(long? parent, string name, byte[]? content)
    {
        var node = new Node { Id = _next++, ParentId = parent, Name = name, IsFolder = content is null };
        if (content is not null)
        {
            node.Versions.Add(content);
        }

        Nodes[node.Id] = node;
        Log.Add(node.Id);
        return node;
    }

    public void Edit(string path, string text) => Edit(path, Encoding.UTF8.GetBytes(text));

    public void Edit(string path, byte[] content) => Change(path, n => n.Versions.Add(content));

    public void Rename(string path, string name) => Change(path, n => n.Name = name);

    public void Move(string path, string? folder) => Change(path, n => n.ParentId = folder is null ? null : At(folder)!.Id);

    public void Trash(string path) => Change(path, n => n.IsTrashed = true);

    public void Change(string path, Action<Node> change)
    {
        var node = At(path) ?? throw new InvalidOperationException(path);
        change(node);
        Log.Add(node.Id);
    }

    public Node? At(string path)
    {
        Node? node = null;
        foreach (var part in path.Split('/'))
        {
            node = Nodes.Values.SingleOrDefault(n => n.ParentId == node?.Id && n.Name == part && !n.IsTrashed);
            if (node is null)
            {
                return null;
            }
        }

        return node;
    }

    /// <summary>Every file that is not in the trash, by its path below <paramref name="root"/>.</summary>
    public SortedDictionary<string, string> Files(string root)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Walk(long parent, string prefix)
        {
            foreach (var n in Nodes.Values.Where(n => n.ParentId == parent && !n.IsTrashed))
            {
                if (n.IsFolder)
                {
                    Walk(n.Id, prefix + n.Name + "/");
                }
                else
                {
                    files.Add(prefix + n.Name, n.Text);
                }
            }
        }

        if (At(root) is { } top)
        {
            Walk(top.Id, string.Empty);
        }

        return files;
    }

    // ---- the client --------------------------------------------------------------------------------------------------------------

    public Task<DriveEntry?> GetAsync(long id, CancellationToken ct) => Read(() => Nodes.TryGetValue(id, out var n) ? Entry(n) : null);

    public Task<IReadOnlyList<DriveEntry>?> ListAsync(long? folderId, CancellationToken ct) => Read<IReadOnlyList<DriveEntry>?>(() =>
        folderId is { } id && !(Nodes.TryGetValue(id, out var folder) && folder is { IsFolder: true } && !Trashed(folder))
            ? null
            : [.. Nodes.Values.Where(n => n.ParentId == folderId && !n.IsTrashed).Select(Entry)]);

    public Task<byte[]?> ReadAsync(long id, CancellationToken ct) => Read(() => Nodes.TryGetValue(id, out var n) && !Trashed(n) ? n.Versions[^1] : null);

    public Task<DriveFeed> ChangesAsync(string cursor, CancellationToken ct) => Read(() =>
    {
        if (cursor == "lost")
        {
            return new DriveFeed("0", [], [], false, true);
        }

        var from = cursor.Length == 0 ? 0 : int.Parse(cursor);
        var ids = Log.Skip(from).Take(3).Distinct().ToList(); // small pages
        var to = Math.Min(Log.Count, from + 3);
        var live = ids.Where(id => Nodes.TryGetValue(id, out var n) && !Trashed(n)).ToList();
        return new DriveFeed(to.ToString(), [.. live.Select(id => Entry(Nodes[id]))], [.. ids.Except(live)], to < Log.Count, false);
    });

    public Task<bool> WaitAsync(string cursor, TimeSpan timeout, CancellationToken ct) => Read(() => cursor == "lost" || int.Parse(cursor) < Log.Count);

    public Task<DriveEntry> RestoreAsync(long id, CancellationToken ct) => Write(() =>
    {
        var node = Nodes.GetValueOrDefault(id) ?? throw new DriveException(DriveFailure.NotFound, "404");
        node.IsTrashed = false;
        if (node.ParentId is { } p && (!Nodes.TryGetValue(p, out var parent) || Trashed(parent)))
        {
            node.ParentId = null;
        }

        for (var n = 2; Nodes.Values.Any(x => x.Id != id && x.ParentId == node.ParentId && !x.IsTrashed && string.Equals(x.Name, node.Name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            node.Name = $"{Path.GetFileNameWithoutExtension(node.Name)} ({n}){Path.GetExtension(node.Name)}";
        }

        Log.Add(id);
        return Entry(node);
    });

    public Task<DriveEntry> CreateFolderAsync(long? parentId, string name, CancellationToken ct) => Write(() =>
    {
        Free(parentId, name, 0);
        return Entry(Add(parentId, name, (byte[]?)null));
    });

    public Task<DriveEntry> CreateFileAsync(long parentId, string name, byte[] content, CancellationToken ct) => Write(() =>
    {
        Free(parentId, name, 0);
        return Entry(Add(parentId, name, content));
    });

    public Task<DriveEntry> WriteAsync(long id, string etag, byte[] content, CancellationToken ct) => Write(() =>
    {
        var node = Live(id);
        if (etag != ETag(node))
        {
            throw new DriveException(DriveFailure.Changed, "412", Entry(node));
        }

        node.Versions.Add(content);
        Log.Add(id);
        return Entry(node);
    });

    public Task<DriveEntry> RenameAsync(long id, string name, CancellationToken ct) => Write(() =>
    {
        var node = Live(id);
        Free(node.ParentId, name, id);
        node.Name = name;
        Log.Add(id);
        return Entry(node);
    });

    public Task<DriveEntry> MoveAsync(long id, long parentId, CancellationToken ct) => Write(() =>
    {
        var node = Live(id);
        for (Node? at = Live(parentId); at is not null; at = at.ParentId is { } up ? Nodes[up] : null)
        {
            Assert.True(at.Id != id, "a folder never goes into itself");
        }

        Free(parentId, node.Name, id);
        node.ParentId = parentId;
        Log.Add(id);
        return Entry(node);
    });

    public Task TrashAsync(long id, CancellationToken ct) => Write(() =>
    {
        Live(id).IsTrashed = true;
        Log.Add(id);
        return 0;
    });

    public Task DeleteAsync(long id, CancellationToken ct) => Write(() =>
    {
        Assert.True(!Nodes.TryGetValue(id, out var node) || node.IsTrashed, "only what is in the trash goes for good");
        return Nodes.Remove(id) ? 0 : throw new DriveException(DriveFailure.NotFound, "404");
    });

    private bool Trashed(Node node) => node.IsTrashed || (node.ParentId is { } p && Nodes.TryGetValue(p, out var parent) && Trashed(parent));

    private Node Live(long id) => Nodes.TryGetValue(id, out var node) && !Trashed(node) ? node : throw new DriveException(DriveFailure.NotFound, "404");

    private void Free(long? parentId, string name, long self)
    {
        Assert.Equal(FileNames.Safe(name), name); // a name every file system takes
        if (Nodes.Values.FirstOrDefault(n => n.ParentId == parentId && !n.IsTrashed && n.Id != self && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)) is { } taken)
        {
            throw new DriveException(DriveFailure.NameTaken, "409", Entry(taken));
        }
    }

    private static string ETag(Node n) => $"\"{n.Id}-{n.Versions.Count}\"";

    private DriveEntry Entry(Node n) => n.IsFolder
        ? new DriveEntry(n.Id, n.ParentId, true, n.Name, null, null, Trashed(n))
        : new DriveEntry(n.Id, n.ParentId, false, n.Name, ETag(n), Convert.ToHexStringLower(SHA256.HashData(n.Versions[^1])), Trashed(n), n.Versions[^1].Length);

    private Task<T> Read<T>(Func<T> read) => Down is { } down ? throw new DriveException(down, "down") : Task.FromResult(read());

    private Task<T> Write<T>(Func<T> write)
    {
        if (Down is { } down)
        {
            throw new DriveException(down, "down");
        }

        if (Fail?.Invoke(true) is { } before)
        {
            throw before;
        }

        var result = write();
        Writes++;
        return Fail?.Invoke(false) is { } after ? throw after : Task.FromResult(result);
    }
}
