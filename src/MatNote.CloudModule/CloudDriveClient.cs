using MatCloud.Modules;
using MatNote.Data;
using MatNote.Services.Drive;

namespace MatNote.CloudModule;

/// <summary>The Drive of the account in this MatCloud for MatNote's sync (docs/DRIVE.md step 5): no address, no token, no HTTP.</summary>
internal sealed class CloudDriveClients(IServiceScopeFactory scopes) : IDriveClients
{
    public IDriveClient Create(DriveConnection connection, string secret) => new CloudDriveClient(scopes, connection.PersonId);
}

/// <summary>
/// MatNote's <see cref="IDriveClient"/> on MatCloud's <see cref="ICloudDrives"/>. Every call is a scope of its own and asks for the drive again, like a request over HTTP:
/// an app that was switched off or an account that is gone counts at once, and nothing a run read before is remembered by the Drive's context. What goes wrong inside the
/// Drive is told without its words: they may hold the name of a file.
/// </summary>
internal sealed class CloudDriveClient(IServiceScopeFactory scopes, long personId) : IDriveClient
{
    public Task<DriveEntry?> GetAsync(long id, CancellationToken ct)
        => AskAsync(async drive => await drive.FindAsync(id, ct) is { } item ? Entry(item) : null, ct);

    public Task<IReadOnlyList<DriveEntry>?> ListAsync(long? folderId, CancellationToken ct)
        => AskAsync<IReadOnlyList<DriveEntry>?>(async drive => await drive.ListAsync(folderId, ct) is { } items ? [.. items.Select(Entry)] : null, ct);

    public Task<byte[]?> ReadAsync(long id, CancellationToken ct)
        => AskAsync(async drive =>
        {
            await using var content = await drive.OpenReadAsync(id, ct);
            if (content is null)
            {
                return null;
            }

            using var memory = new MemoryStream();
            await content.CopyToAsync(memory, ct);
            return memory.ToArray();
        }, ct);

    public Task<DriveFeed> ChangesAsync(string cursor, CancellationToken ct)
        => AskAsync(async drive =>
        {
            var page = await drive.ChangesAsync(cursor, ct);
            return new DriveFeed(page.Cursor is { Length: > 0 and <= 100 } next ? next : "0",
                [.. page.Changes.Where(c => c.Item is not null).Select(c => Entry(c.Item!))], [.. page.Changes.Where(c => c.Item is null).Select(c => c.Id)], page.HasMore && !page.IsReset, page.IsReset);
        }, ct);

    public Task<bool> WaitAsync(string cursor, TimeSpan timeout, CancellationToken ct) => AskAsync(drive => drive.WaitAsync(cursor, timeout, ct), ct);

    public Task<DriveEntry> CreateFolderAsync(long? parentId, string name, CancellationToken ct) => ChangeAsync(drive => drive.CreateFolderAsync(parentId, name, ct), ct);

    public Task<DriveEntry> CreateFileAsync(long parentId, string name, byte[] content, CancellationToken ct)
        => ChangeAsync(drive => drive.CreateFileAsync(parentId, name, new MemoryStream(content, writable: false), content.Length, ct), ct);

    public Task<DriveEntry> WriteAsync(long id, string etag, byte[] content, CancellationToken ct)
        => ChangeAsync(drive => drive.WriteAsync(id, etag, new MemoryStream(content, writable: false), content.Length, ct), ct);

    public Task<DriveEntry> RenameAsync(long id, string name, CancellationToken ct) => ChangeAsync(drive => drive.RenameAsync(id, name, ct), ct);

    public Task<DriveEntry> MoveAsync(long id, long parentId, CancellationToken ct) => ChangeAsync(drive => drive.MoveAsync(id, parentId, ct), ct);

    public Task TrashAsync(long id, CancellationToken ct) => ChangeAsync(drive => drive.TrashAsync(id, ct), ct);

    public Task<DriveEntry> RestoreAsync(long id, CancellationToken ct) => ChangeAsync(drive => drive.RestoreAsync(id, ct), ct);

    public Task DeleteAsync(long id, CancellationToken ct)
        => AskAsync(async drive =>
        {
            var failure = await drive.DeleteAsync(id, ct);
            return failure == CloudDriveFailure.None ? true : throw Failed(failure, null);
        }, ct);

    private Task<DriveEntry> ChangeAsync(Func<ICloudDrive, Task<CloudDriveAnswer>> change, CancellationToken ct)
        => AskAsync(async drive =>
        {
            var answer = await change(drive);
            return answer is { Ok: true, Item: { } item } ? Entry(item) : throw Failed(answer.Failure, answer.Current);
        }, ct);

    private async Task<T> AskAsync<T>(Func<ICloudDrive, Task<T>> ask, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            var drive = await scope.ServiceProvider.GetRequiredService<ICloudDrives>().OpenAsync(personId, NoteModule.Id, ct)
                ?? throw new DriveException(DriveFailure.Refused, "The Drive of the account is switched off.");
            return await ask(drive);
        }
        catch (Exception ex) when (ex is not DriveException && !(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            throw new DriveException(DriveFailure.Unreachable, $"The Drive failed ({ex.GetType().Name}).");
        }
    }

    private static DriveException Failed(CloudDriveFailure failure, CloudDriveItem? current)
        => new(failure switch
        {
            CloudDriveFailure.NotFound => DriveFailure.NotFound,
            CloudDriveFailure.NameTaken => DriveFailure.NameTaken,
            CloudDriveFailure.Changed => DriveFailure.Changed,
            CloudDriveFailure.Full => DriveFailure.Full,
            _ => DriveFailure.Refused,
        }, $"The Drive said {failure}.", current is null ? null : Entry(current));

    private static DriveEntry Entry(CloudDriveItem i) => new(i.Id, i.ParentId, i.IsFolder, i.Name, i.ETag, i.Sha256?.ToLowerInvariant(), i.IsTrashed, i.Size, i.Url);
}
