using MatNote.Data;
using MatNote.Services;
using MatNote.Services.Drive;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace MatNote.Tests.Product;

/// <summary>A MatNote with a person, a Drive and their connection.</summary>
internal sealed class DriveStage : IAsyncDisposable
{
    public const string Address = "https://notes.example/Notes/View?id=";

    private readonly TempDatabase _database;
    private readonly FakeNoteHost _host;

    private DriveStage(TempDatabase database, ServiceProvider services, FakeNoteHost host)
    {
        _database = database;
        _host = host;
        Services = services;
        Scope = services.CreateScope();
    }

    public ServiceProvider Services { get; }

    public IServiceScope Scope { get; private set; }

    public FakeDrive Drive => (FakeDrive)Services.GetRequiredService<IDriveClients>();

    public NoteDb Db => Scope.ServiceProvider.GetRequiredService<NoteDb>();

    public DriveConnectionService Connections => Scope.ServiceProvider.GetRequiredService<DriveConnectionService>();

    public static async Task<DriveStage?> CreateAsync(bool connect = true)
    {
        if (TempDatabase.Server() is not { } server)
        {
            return null;
        }

        var database = await TempDatabase.CreateAsync(server);
        // hundreds of runs: the connections are used again, or the computer runs out of ports
        var host = new FakeNoteHost(new NpgsqlConnectionStringBuilder(database.ConnectionString) { Pooling = true, MaxPoolSize = 5 }.ConnectionString);
        var services = await host.ServicesAsync(s => s.AddSingleton<IDriveClients>(new FakeDrive()));
        var stage = new DriveStage(database, services, host);
        if (connect)
        {
            await stage.ConnectAsync();
        }

        return stage;
    }

    public async Task ConnectAsync(long? folder = null, string path = "MatNote")
    {
        var connection = await Connections.SignedInAsync(1, new DriveSignedIn(DriveKind.MatDrive, "https://drive.example", "alex@example.com", "secret", "MatNote (test)"));
        await Connections.SetUpAsync(connection, folder, DriveConnectionService.PathParts(path)!, Address);
    }

    /// <summary>A new request: nothing of the last one is remembered.</summary>
    public void Fresh()
    {
        Scope.Dispose();
        Scope = Services.CreateScope();
    }

    public async Task<Note> NoteAsync(string title, string content, long? folder = null, NoteType type = NoteType.Markdown)
    {
        var note = new Note { OwnerId = 1, CreateUserId = 1, Title = title, Type = type, FolderId = folder, Content = content };
        await Scope.ServiceProvider.GetRequiredService<NoteService>().SaveAsync(note, null, null);
        return note;
    }

    public async Task ChangeAsync(long id, Action<Note> change)
    {
        Fresh();
        var note = await Db.Notes.SingleAsync(n => n.Id == id);
        change(note);
        await Scope.ServiceProvider.GetRequiredService<NoteService>().SaveAsync(note, null, null);
    }

    public async Task<long> FolderAsync(string name, long? parent = null)
    {
        var folder = new Folder { OwnerId = 1, Name = name, ParentId = parent };
        Db.Folders.Add(folder);
        await Db.SaveChangesAsync();
        return folder.Id;
    }

    /// <summary>The notes that are not in the trash, by their title.</summary>
    public async Task<Dictionary<string, Note>> NotesAsync()
    {
        Fresh();
        return await Db.Notes.AsNoTracking().ToDictionaryAsync(n => n.Title);
    }

    public async Task DeleteAsync(params long[] ids)
    {
        Fresh();
        foreach (var note in await Db.Notes.Where(n => ids.Contains(n.Id)).ToListAsync())
        {
            await Scope.ServiceProvider.GetRequiredService<NoteService>().DeleteAsync(note);
        }
    }

    /// <summary>One run in the way the worker does it.</summary>
    public async Task<DriveConnection?> SyncAsync()
    {
        Fresh();
        var worker = new DriveSyncWorker(Services.GetRequiredService<IServiceScopeFactory>(), new DriveWake(), NullLogger<DriveSyncWorker>.Instance);
        if (await Db.DriveConnections.AsNoTracking().FirstOrDefaultAsync() is { } before)
        {
            _host.Actor = null; // nobody is signed in while the worker runs
            await worker.RunOneAsync(before.Id, CancellationToken.None);
            _host.Actor = FakeNoteHost.Alex;
        }

        return await Db.DriveConnections.AsNoTracking().FirstOrDefaultAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Scope.Dispose();
        await Services.DisposeAsync();
        await using (var connection = new NpgsqlConnection(_host.ConnectionString))
        {
            NpgsqlConnection.ClearPool(connection);
        }

        await _database.DisposeAsync();
    }
}
