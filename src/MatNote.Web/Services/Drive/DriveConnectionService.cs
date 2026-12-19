using System.Security.Cryptography;
using MatNote.Data;
using MatNote.Services.Export;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services.Drive;

/// <summary>The notes of a person as files: those that become one, and those that do not (rich text; Word, Excel, PDF and other files).</summary>
public sealed record DrivePreview(int Files, int RichText, int Others);

/// <summary>Makes the client of a connection (a test puts a Drive in memory here).</summary>
public interface IDriveClients
{
    IDriveClient Create(DriveConnection connection, string secret);
}

internal sealed class HttpDriveClients(IHttpClientFactory http) : IDriveClients
{
    public IDriveClient Create(DriveConnection connection, string secret)
        => new HttpDriveClient(http.CreateClient(HttpDriveClient.HttpClientName), connection.Kind, connection.Server, connection.Account, secret, connection.DeviceName);
}

/// <summary>
/// The connection of a person with a Drive (docs/DRIVE.md section 6): what the page <c>/Connections</c> does. Only the person themselves ever sees or changes it; an
/// administrator does not. The token or app password is kept protected and never shown.
/// </summary>
public sealed class DriveConnectionService(NoteDb db, DriveSignIns signIns, IDriveClients clients, IDataProtectionProvider protection, DriveWake wake)
{
    private readonly IDataProtector _protector = protection.CreateProtector("MatNote.Drive");

    public Task<DriveConnection?> FindAsync(long personId, CancellationToken ct = default) => db.DriveConnections.FirstOrDefaultAsync(c => c.PersonId == personId, ct);

    /// <summary>The client of a connection, or null when it is signed out or its secret cannot be read any more (other data protection keys).</summary>
    public IDriveClient? ClientOf(DriveConnection connection)
        => connection.Kind == DriveKind.Host ? clients.Create(connection, string.Empty)
            : SecretOf(connection) is { Length: > 0 } secret ? clients.Create(connection, secret) : null;

    /// <summary>The connection with the Drive of the host (<see cref="Hosting.NoteAddresses.HostDrive"/>): there is nothing to sign in to, so it only waits for its choices.</summary>
    public async Task<DriveConnection> HostAsync(long personId, CancellationToken ct = default)
    {
        if (await FindAsync(personId, ct) is { } there)
        {
            return there;
        }

        var connection = new DriveConnection { PersonId = personId, Kind = DriveKind.Host, State = DriveState.Setup };
        db.DriveConnections.Add(connection);
        await db.SaveChangesAsync(ct);
        return connection;
    }

    /// <summary>Whether a note of the person is a file on their Drive.</summary>
    public Task<bool> HasFileAsync(long personId, long noteId, CancellationToken ct = default) => FileOf(personId, f => f.NoteId == noteId && f.ItemId > 0).AnyAsync(ct);

    /// <summary>The note of the person a file on the Drive of the host is, or null.</summary>
    public async Task<long?> NoteOfItemAsync(long personId, long itemId, CancellationToken ct = default)
        => await FileOf(personId, f => f.ItemId == itemId && f.Connection!.Kind == DriveKind.Host).Select(f => f.NoteId).FirstOrDefaultAsync(ct) is { } id
           && await db.Notes.AnyAsync(n => n.Id == id && n.OwnerId == personId, ct) ? id : null;

    /// <summary>The page of the Drive that shows the file of a note; null when there is none, or the Drive does not say it. Never an address outside the connected Drive.</summary>
    public async Task<string?> PageOfAsync(long personId, long noteId, CancellationToken ct = default)
    {
        if (await FindAsync(personId, ct) is not { } connection || ClientOf(connection) is not { } drive
            || await FileOf(personId, f => f.NoteId == noteId && f.ItemId > 0).Select(f => (long?)f.ItemId).FirstOrDefaultAsync(ct) is not { } item)
        {
            return null;
        }

        var url = (await drive.GetAsync(item, ct))?.WebUrl;
        var inside = connection.Kind == DriveKind.Host ? "/" : connection.Server + "/";
        return url is not null && url.StartsWith(inside, StringComparison.OrdinalIgnoreCase) && !url.StartsWith("//", StringComparison.Ordinal) && !url.Contains('\\') ? url : null;
    }

    private IQueryable<DriveFile> FileOf(long personId, System.Linq.Expressions.Expression<Func<DriveFile, bool>> which)
        => db.DriveFiles.AsNoTracking().Where(f => f.Connection!.PersonId == personId && !f.IsGone).Where(which);

    /// <summary>
    /// The person allowed the sign-in. The same account again (the sign-in had ended): everything goes on where it was. Another one: a new connection, and the files at
    /// the old place are no longer MatNote's.
    /// </summary>
    public async Task<DriveConnection> SignedInAsync(long personId, DriveSignedIn signedIn, CancellationToken ct = default)
    {
        var connection = await FindAsync(personId, ct);
        if (connection is not null && (connection.Server != signedIn.Server || connection.Kind != signedIn.Kind || connection.Account != signedIn.Account))
        {
            db.DriveConnections.Remove(connection);
            await db.SaveChangesAsync(ct);
            connection = null;
        }

        if (connection is null)
        {
            connection = new DriveConnection { PersonId = personId, Kind = signedIn.Kind, Server = signedIn.Server, Account = signedIn.Account, State = DriveState.Setup };
            db.DriveConnections.Add(connection);
        }
        else if (connection.State == DriveState.SignedOut)
        {
            connection.State = connection.RootItemId == 0 ? DriveState.Setup : DriveState.Active;
            connection.Problem = DriveProblem.None;
            Soon(connection);
        }

        connection.Secret = _protector.Protect(signedIn.Secret);
        connection.DeviceName = signedIn.DeviceName;
        await db.SaveChangesAsync(ct);
        wake.Now();
        return connection;
    }

    /// <summary>The parts of a path the person typed (<c>Documents/MatNote</c>), each a name every file system takes; null when it is none.</summary>
    public static IReadOnlyList<string>? PathParts(string? path)
    {
        var parts = (path ?? string.Empty).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length is > 0 and <= 10 && parts.All(p => FileNames.Safe(p, string.Empty) == p) ? parts : null;
    }

    /// <summary>
    /// The person chose what goes where: the folder is looked up on the Drive, or made, and the sync starts. <paramref name="noteAddress"/>: what goes in front of the id of a
    /// note for its address in this MatNote. <paramref name="prepare"/> runs when the folder is there and before the first sync (the conversion of the notes). A
    /// <see cref="DriveException"/> when the Drive does not do it.
    /// </summary>
    public async Task SetUpAsync(DriveConnection connection, long? noteFolderId, IReadOnlyList<string> path, string noteAddress, Func<Task>? prepare = null, CancellationToken ct = default)
    {
        var drive = ClientOf(connection) ?? throw new DriveException(DriveFailure.SignedOut, "The sign-in cannot be read.");
        long? parent = null;
        foreach (var name in path)
        {
            var found = (await drive.ListAsync(parent, ct))?.FirstOrDefault(e => FileNames.Key(e.Name) == FileNames.Key(name));
            if (found is { IsFolder: false })
            {
                throw new DriveException(DriveFailure.NameTaken, "A file has the name of the folder.", found);
            }

            parent = (found ?? await drive.CreateFolderAsync(parent, name, ct)).Id;
        }

        if (prepare is not null)
        {
            await prepare();
        }

        await db.DriveFiles.Where(f => f.ConnectionId == connection.Id).ExecuteDeleteAsync(ct);
        connection.RootItemId = parent!.Value;
        connection.RootPath = string.Join('/', path);
        connection.FolderId = noteFolderId;
        connection.NoteAddress = noteAddress;
        connection.Cursor = string.Empty;
        connection.State = DriveState.Active;
        connection.Problem = DriveProblem.None;
        Soon(connection);
        await db.SaveChangesAsync(ct);
        wake.Now();
    }

    /// <summary>A sync now; also the answer to a problem that is tried again.</summary>
    public Task RequestAsync(long personId, CancellationToken ct = default) => ChangeAsync(personId, c => c.State == DriveState.Active, _ => { }, ct);

    public Task PauseAsync(long personId, CancellationToken ct = default) => ChangeAsync(personId, c => c.State == DriveState.Active, c => c.State = DriveState.Paused, ct);

    public Task ResumeAsync(long personId, CancellationToken ct = default) => ChangeAsync(personId, c => c.State == DriveState.Paused, c => c.State = DriveState.Active, ct);

    /// <summary>The person agrees that the files of the many notes that are gone go too.</summary>
    public Task AllowRemovalsAsync(long personId, CancellationToken ct = default)
        => ChangeAsync(personId, c => c is { State: DriveState.Stopped, Problem: DriveProblem.ManyRemovals }, c => (c.State, c.AllowRemovals) = (DriveState.Active, true), ct);

    /// <summary>The notes of the many files that are gone on the Drive go into the trash too.</summary>
    public Task AllowNoteRemovalsAsync(long personId, CancellationToken ct = default)
        => ChangeAsync(personId, c => c is { State: DriveState.Stopped, Problem: DriveProblem.ManyFilesGone }, c => (c.State, c.AllowNoteRemovals) = (DriveState.Active, true), ct);

    /// <summary>The files that are gone on the Drive are made again.</summary>
    public Task RemakeFilesAsync(long personId, CancellationToken ct = default)
        => ChangeAsync(personId, c => c is { State: DriveState.Stopped, Problem: DriveProblem.ManyFilesGone }, c => (c.State, c.RemakeFiles) = (DriveState.Active, true), ct);

    /// <summary>The many files that are on the Drive become notes.</summary>
    public Task AllowArrivalsAsync(long personId, CancellationToken ct = default)
        => ChangeAsync(personId, c => c is { State: DriveState.Stopped, Problem: DriveProblem.ManyFilesNew }, c => (c.State, c.AllowArrivals) = (DriveState.Active, true), ct);

    /// <summary>The person wants the notes written over the files that MatNote cannot read.</summary>
    public Task OverwriteAsync(long personId, CancellationToken ct = default) => ChangeAsync(personId, c => c.State == DriveState.Active, c => c.AllowOverwrite = true, ct);

    /// <summary>Choose the notes and the folder again (one of them is gone). The files at the old place are no longer MatNote's.</summary>
    public async Task ChooseAgainAsync(long personId, CancellationToken ct = default)
    {
        if (await FindAsync(personId, ct) is { State: DriveState.Stopped } connection)
        {
            connection.RootItemId = 0;
            connection.State = DriveState.Setup;
            connection.Problem = DriveProblem.None;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Ends the connection. The files stay on the Drive, or (<paramref name="withFiles"/>) go into its trash first – then the sync does that and ends the connection.</summary>
    public async Task DisconnectAsync(long personId, bool withFiles, CancellationToken ct = default)
    {
        signIns.Cancel(personId);
        if (await FindAsync(personId, ct) is not { } connection)
        {
            return;
        }

        if (withFiles && connection.RootItemId != 0 && connection.State is not (DriveState.Setup or DriveState.SignedOut or DriveState.Leaving))
        {
            connection.State = DriveState.Leaving;
            connection.Problem = DriveProblem.None;
            Soon(connection);
            await db.SaveChangesAsync(ct);
            wake.Now();
            return;
        }

        await EndAsync(connection, ct);
    }

    /// <summary>Forgets the connection and its token, and tells a MatCloud.</summary>
    internal async Task EndAsync(DriveConnection connection, CancellationToken ct)
    {
        var secret = SecretOf(connection) ?? string.Empty;
        await db.DriveConnections.Where(c => c.Id == connection.Id).ExecuteDeleteAsync(ct);
        await signIns.SignOutAsync(connection.Kind, connection.Server, secret, ct);
    }

    /// <summary>After a restore of a backup (a host calls it): the notes may be older than the files, so nothing is written before the person says so.</summary>
    public static Task<int> PauseAllAsync(NoteDb db, CancellationToken ct = default)
        => db.DriveConnections.Where(c => c.State == DriveState.Active || c.State == DriveState.Leaving || c.State == DriveState.Stopped)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.State, DriveState.Paused).SetProperty(c => c.Problem, DriveProblem.Restored), ct);

    /// <summary>The files of a connection, and those of them MatNote cannot read.</summary>
    public async Task<(int Files, int Changed)> FilesAsync(DriveConnection connection, CancellationToken ct = default)
    {
        var files = db.DriveFiles.Where(f => f.ConnectionId == connection.Id && f.NoteId != null && !f.IsGone);
        return (await files.CountAsync(ct), await files.CountAsync(f => f.IsChanged, ct));
    }

    /// <summary>The notes whose file MatNote cannot read (id and title).</summary>
    public async Task<List<(long Id, string Title)>> ChangedAsync(DriveConnection connection, int limit, CancellationToken ct = default)
        => (await db.Notes.AsNoTracking().Where(n => db.DriveFiles.Any(f => f.ConnectionId == connection.Id && f.NoteId == n.Id && f.IsChanged))
            .OrderBy(n => n.Title).Take(limit).Select(n => new { n.Id, n.Title }).ToListAsync(ct)).ConvertAll(n => (n.Id, n.Title));

    /// <summary>Which of the person's notes are files.</summary>
    public async Task<DrivePreview> PreviewAsync(long personId, CancellationToken ct = default)
    {
        var counts = await db.Notes.Where(n => n.OwnerId == personId).GroupBy(n => n.Type).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var files = counts.GetValueOrDefault(NoteType.Markdown) + counts.GetValueOrDefault(NoteType.PlainText) + counts.GetValueOrDefault(NoteType.Protected);
        var rich = counts.GetValueOrDefault(NoteType.RichText);
        return new DrivePreview(files, rich, counts.Values.Sum() - files - rich);
    }

    private async Task ChangeAsync(long personId, Func<DriveConnection, bool> may, Action<DriveConnection> change, CancellationToken ct)
    {
        if (await FindAsync(personId, ct) is { } connection && may(connection))
        {
            change(connection);
            connection.Problem = DriveProblem.None;
            Soon(connection);
            await db.SaveChangesAsync(ct);
            // a run that begins in this moment may have taken the request back since the record was read: said once more, whatever was read
            await db.DriveConnections.Where(c => c.Id == connection.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsRequested, true), ct);
            wake.Now();
        }
    }

    private static void Soon(DriveConnection connection)
    {
        connection.IsRequested = true;
        connection.NextTryDate = null;
        connection.Failures = 0;
    }

    private string? SecretOf(DriveConnection connection)
    {
        if (connection.Secret.Length == 0)
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(connection.Secret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
