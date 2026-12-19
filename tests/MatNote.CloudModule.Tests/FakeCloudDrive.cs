using System.Security.Cryptography;
using System.Text;
using MatCloud.Modules;

namespace MatNote.CloudModule.Tests;

/// <summary>The Drive of one account behind the contract (MatCloud.Modules 1.7), in memory; also the files a person opens in the browser.</summary>
public sealed class FakeCloudDrive(long owner) : ICloudDrives, ICloudDrive, ICloudFiles
{
    private sealed class Node
    {
        public long Id { get; init; }

        public long? Parent { get; set; }

        public bool IsFolder { get; init; }

        public string Name { get; set; } = string.Empty;

        public byte[] Content { get; set; } = [];

        public int Version { get; set; } = 1;

        public bool IsTrashed { get; set; }

        public long Seq { get; set; }
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<long, Node> _nodes = [];
    private long _seq;

    public bool Enabled { get; set; } = true;

    /// <summary>Throws as a broken database would, with the name of a file in the message.</summary>
    public bool IsBroken { get; set; }

    public List<(long User, string App)> Asked { get; } = [];

    public Task<ICloudDrive?> OpenAsync(long userId, string app, CancellationToken ct = default)
    {
        lock (_lock)
        {
            Asked.Add((userId, app));
        }

        if (IsBroken)
        {
            throw new InvalidOperationException("Geheim.md");
        }

        return Task.FromResult<ICloudDrive?>(Enabled && userId == owner && app == "note" ? this : null);
    }

    public Task<CloudDriveItem?> FindAsync(long id, CancellationToken ct = default) => Locked(() => _nodes.TryGetValue(id, out var n) ? Item(n) : null);

    public Task<IReadOnlyList<CloudDriveItem>?> ListAsync(long? folderId, CancellationToken ct = default)
        => Locked<IReadOnlyList<CloudDriveItem>?>(() => folderId is { } id && !IsLive(id) ? null : [.. _nodes.Values.Where(n => n.Parent == folderId && !n.IsTrashed).Select(Item)]);

    public Task<Stream?> OpenReadAsync(long id, CancellationToken ct = default)
        => Locked<Stream?>(() => IsLive(id) && !_nodes[id].IsFolder ? new MemoryStream(_nodes[id].Content) : null);

    public Task<CloudDriveChanges> ChangesAsync(string cursor, CancellationToken ct = default)
        => Locked(() =>
        {
            var from = cursor.Length == 0 ? 0 : long.Parse(cursor, System.Globalization.CultureInfo.InvariantCulture);
            return new CloudDriveChanges(_seq.ToString(System.Globalization.CultureInfo.InvariantCulture),
                [.. _nodes.Values.Where(n => n.Seq > from).Select(n => new CloudDriveChange(n.Id, IsLive(n.Id) ? Item(n) : null))], false, false);
        });

    public async Task<bool> WaitAsync(string cursor, TimeSpan timeout, CancellationToken ct = default)
    {
        for (var until = DateTime.UtcNow + timeout; ; await Task.Delay(100, ct))
        {
            if ((await ChangesAsync(cursor, ct)).Changes.Count > 0 || DateTime.UtcNow >= until)
            {
                return (await ChangesAsync(cursor, ct)).Changes.Count > 0;
            }
        }
    }

    public Task<CloudDriveAnswer> CreateFolderAsync(long? parentId, string name, CancellationToken ct = default) => AddAsync(parentId, name, true, []);

    public Task<CloudDriveAnswer> CreateFileAsync(long? parentId, string name, Stream content, long size, CancellationToken ct = default) => AddAsync(parentId, name, false, Read(content, size));

    public Task<CloudDriveAnswer> WriteAsync(long id, string etag, Stream content, long size, CancellationToken ct = default)
        => ChangeAsync(id, n => Item(n).ETag != etag ? CloudDriveAnswer.Fail(CloudDriveFailure.Changed, Item(n)) : null, n => (n.Content, n.Version) = (Read(content, size), n.Version + 1));

    public Task<CloudDriveAnswer> RenameAsync(long id, string name, CancellationToken ct = default) => ChangeAsync(id, n => Taken(n.Parent, name, id), n => n.Name = name);

    public Task<CloudDriveAnswer> MoveAsync(long id, long? parentId, CancellationToken ct = default) => ChangeAsync(id, n => Taken(parentId, n.Name, id), n => n.Parent = parentId);

    public Task<CloudDriveAnswer> TrashAsync(long id, CancellationToken ct = default) => ChangeAsync(id, _ => null, n => n.IsTrashed = true);

    public Task<CloudDriveAnswer> RestoreAsync(long id, CancellationToken ct = default)
        => Locked(() =>
        {
            if (!_nodes.TryGetValue(id, out var n))
            {
                return CloudDriveAnswer.Fail(CloudDriveFailure.NotFound);
            }

            (n.IsTrashed, n.Seq) = (false, ++_seq);
            return CloudDriveAnswer.Success(Item(n));
        });

    public Task<CloudDriveFailure> DeleteAsync(long id, CancellationToken ct = default)
        => Locked(() => !_nodes.TryGetValue(id, out var n) ? CloudDriveFailure.NotFound : !n.IsTrashed ? CloudDriveFailure.Refused : _nodes.Remove(id) ? CloudDriveFailure.None : CloudDriveFailure.NotFound);

    /// <summary>The live files and their texts, by path.</summary>
    public Dictionary<string, string> Files()
    {
        lock (_lock)
        {
            return _nodes.Values.Where(n => !n.IsFolder && IsLive(n.Id)).ToDictionary(Path, n => Encoding.UTF8.GetString(n.Content));
        }
    }

    public CloudDriveItem At(string path)
    {
        lock (_lock)
        {
            return Item(_nodes.Values.Single(n => IsLive(n.Id) && Path(n) == path));
        }
    }

    // ---- the files of the browser ---------------------------------------------------------------------------------------------------

    public CloudFileRef? Resolve(string? token, Actor actor, string app)
        => app == "note" && token?.Split('-') is ["drive", var id, var user] && user == actor.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture) ? new CloudFileRef("drive", id) : null;

    public async Task<CloudFileInfo?> InfoAsync(Actor actor, CloudFileRef file, CancellationToken ct = default)
        => await FindAsync(long.Parse(file.Id, System.Globalization.CultureInfo.InvariantCulture), ct) is { IsFolder: false, IsTrashed: false } i ? new CloudFileInfo(file, i.Name, i.Size, i.ETag!, true, "Meine Ablage", "/Drive/drive") : null;

    public Task<Stream?> OpenReadAsync(Actor actor, CloudFileRef file, CancellationToken ct = default) => OpenReadAsync(long.Parse(file.Id, System.Globalization.CultureInfo.InvariantCulture), ct);

    public Task<IReadOnlyList<FileHandler>> HandlersForAsync(string fileName, FileAction action = FileAction.View, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<FileHandler>> CreatorsAsync(CancellationToken ct = default) => throw new NotSupportedException();

    public Task<string?> OpenUrlAsync(Actor actor, CloudFileRef file, string fileName, string? handlerId = null, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<CloudFileSave> SaveAsync(Actor actor, CloudFileRef file, Stream content, string ifMatch, string app, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<CloudFileSave> CreateAsync(Actor actor, CloudFileRef nextTo, string name, Stream content, string app, CancellationToken ct = default) => throw new NotSupportedException();

    private Task<CloudDriveAnswer> AddAsync(long? parent, string name, bool folder, byte[] content)
        => Locked(() =>
        {
            if (parent is { } p && !IsLive(p))
            {
                return CloudDriveAnswer.Fail(CloudDriveFailure.NotFound);
            }

            if (Taken(parent, name, null) is { } taken)
            {
                return taken;
            }

            var node = new Node { Id = 100 + ++_seq, Parent = parent, IsFolder = folder, Name = name, Content = content, Seq = _seq };
            _nodes.Add(node.Id, node);
            return CloudDriveAnswer.Success(Item(node));
        });

    private Task<CloudDriveAnswer> ChangeAsync(long id, Func<Node, CloudDriveAnswer?> refuse, Action<Node> change)
        => Locked(() =>
        {
            if (!IsLive(id))
            {
                return CloudDriveAnswer.Fail(CloudDriveFailure.NotFound);
            }

            var node = _nodes[id];
            if (refuse(node) is { } refused)
            {
                return refused;
            }

            change(node);
            node.Seq = ++_seq;
            return CloudDriveAnswer.Success(Item(node));
        });

    private CloudDriveAnswer? Taken(long? parent, string name, long? except)
        => _nodes.Values.FirstOrDefault(n => n.Parent == parent && !n.IsTrashed && n.Id != except && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)) is { } there
            ? CloudDriveAnswer.Fail(CloudDriveFailure.NameTaken, Item(there)) : null;

    private bool IsLive(long id) => _nodes.TryGetValue(id, out var n) && !n.IsTrashed && (n.Parent is not { } p || IsLive(p));

    private string Path(Node n) => n.Parent is { } p ? Path(_nodes[p]) + "/" + n.Name : n.Name;

    private static CloudDriveItem Item(Node n) => n.IsFolder
        ? new CloudDriveItem(n.Id, n.Parent, true, n.Name, IsTrashed: n.IsTrashed, Url: "/Drive/drive/folder/" + n.Id)
        : new CloudDriveItem(n.Id, n.Parent, false, n.Name, n.Content.Length, $"\"{n.Id}.{n.Version}\"", Convert.ToHexString(SHA256.HashData(n.Content)), n.IsTrashed, "/Drive/drive/view/" + n.Id);

    private static byte[] Read(Stream content, long size)
    {
        using var memory = new MemoryStream();
        content.CopyTo(memory);
        Assert.Equal(size, memory.Length);
        return memory.ToArray();
    }

    private Task<T> Locked<T>(Func<T> work)
    {
        lock (_lock)
        {
            return Task.FromResult(work());
        }
    }
}
