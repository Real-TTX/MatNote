using System.Collections.Concurrent;
using MatNote.Data;
using MatNote.Hosting;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services.Drive;

/// <summary>Wakes the sync (somebody does not want to wait for its next look) and knows which connections it is working on.</summary>
public sealed class DriveWake
{
    private readonly SemaphoreSlim _bell = new(0, 1);
    private readonly ConcurrentDictionary<long, byte> _running = new();

    /// <summary>Whether a sync of this connection runs in this moment.</summary>
    public bool IsRunning(long connectionId) => _running.ContainsKey(connectionId);

    internal void Started(long connectionId) => _running[connectionId] = 0;

    internal void Ended(long connectionId) => _running.TryRemove(connectionId, out _);

    public void Now()
    {
        try
        {
            _bell.Release();
        }
        catch (SemaphoreFullException)
        {
            // it is awake already
        }
    }

    internal Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _bell.WaitAsync(timeout, ct);
}

/// <summary>
/// Runs the syncs with the Drives (docs/DRIVE.md section 5), where the host switched them on (<see cref="Hosting.NoteAddresses.DriveConnections"/>). A person's notes go to
/// their Drive when they were left alone for a minute, at the latest ten minutes after the first change: not at every pause while typing, or the Drive would keep a
/// version of each. What is asked for goes at once. What changes on the Drive comes a few seconds later: one question per connection waits there for the next change
/// (<see cref="WatchAsync"/>). A Drive that does not answer is tried again after 1, 5, 15, then every 60 minutes; the notes work as always meanwhile.
/// </summary>
public sealed class DriveSyncWorker(IServiceScopeFactory scopes, DriveWake wake, ILogger<DriveSyncWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Latest = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(15);
    private static readonly int[] RetryMinutes = [1, 5, 15, 60];

    /// <summary>The name a note gets its changes of the Drive from (<see cref="Note.UpdateSource"/>).</summary>
    public const string Source = "Drive";

    /// <summary>How long one question waits at the Drive, and how long nothing must change there before the changes are fetched (an editor that saves in steps).</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);

    /// <summary>Everything is compared at least this often, whatever the Drive said.</summary>
    private static readonly TimeSpan Anyway = TimeSpan.FromHours(6);

    /// <summary>How many Drives are written at the same time.</summary>
    private const int AtOnce = 4;

    private readonly ConcurrentDictionary<long, DateTime> _waiting = new();
    private readonly ConcurrentDictionary<long, Task> _running = new();
    private readonly ConcurrentDictionary<long, Task> _watching = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var id in (await DueAsync(DateTime.UtcNow, stoppingToken)).Where(id => !_running.ContainsKey(id)).Take(Math.Max(0, AtOnce - _running.Count)).ToList())
                {
                    _running[id] = RunAndForgetAsync(id, stoppingToken);
                }

                foreach (var id in (await ActiveAsync(stoppingToken)).Where(id => !_watching.ContainsKey(id)).ToList())
                {
                    _watching[id] = WatchAndForgetAsync(id, stoppingToken);
                }

                await wake.WaitAsync(Look, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The connections to the Drives could not be read; they are looked at again.");
                await Task.Delay(Look, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }

        await Task.WhenAll(_running.Values.Concat(_watching.Values));
    }

    private async Task WatchAndForgetAsync(long id, CancellationToken ct)
    {
        await Task.Yield();
        try
        {
            await WatchAsync(id, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // MatNote stops
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The changes of connection {Connection} could not be watched; it is tried again.", id);
            await Task.Delay(TimeSpan.FromMinutes(1), ct).ContinueWith(_ => { }, TaskScheduler.Default);
        }
        finally
        {
            _watching.TryRemove(id, out _);
        }
    }

    private async Task<List<long>> ActiveAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<NoteDb>().DriveConnections.AsNoTracking().Where(c => c.State == DriveState.Active).Select(c => c.Id).ToListAsync(ct);
    }

    /// <summary>
    /// Waits at the Drive for changes, as long as the connection is active, and asks for a sync when one concerns the notes (what MatNote wrote itself does not). The cursor
    /// of the Drive's feed is kept, so nothing is missed while MatNote was off. A Drive without the feed is compared every five minutes.
    /// </summary>
    internal async Task WatchAsync(long id, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NoteDb>();
            if (await db.DriveConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.State == DriveState.Active, ct) is not { } connection
                || scope.ServiceProvider.GetRequiredService<DriveConnectionService>().ClientOf(connection) is not { } drive)
            {
                return;
            }

            try
            {
                if (connection.Cursor.Length == 0)
                {
                    // from here on. What was written there after the first sync read the folder, and before this look, is in it too
                    if ((await LookAsync(db, drive, connection, ct)).Concerns)
                    {
                        await db.DriveConnections.Where(c => c.Id == id && c.State == DriveState.Active).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsRequested, true), ct);
                        wake.Now();
                    }

                    continue;
                }

                if (!await drive.WaitAsync(connection.Cursor, Wait, ct))
                {
                    continue;
                }

                // until it is quiet there; somebody who saves on and on does not hold it up for longer than half a minute
                var concerns = false;
                for (var more = 6; more > 0; more--)
                {
                    await Task.Delay(Settle, ct);
                    if (await db.DriveConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is not { } now)
                    {
                        return;
                    }

                    var (news, cursor) = await LookAsync(db, drive, now, ct);
                    concerns |= news;
                    if (!concerns || !await drive.WaitAsync(cursor, TimeSpan.Zero, ct))
                    {
                        break;
                    }
                }

                if (concerns)
                {
                    await db.DriveConnections.Where(c => c.Id == id && c.State == DriveState.Active).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsRequested, true), ct);
                    wake.Now();
                }
            }
            catch (DriveException ex)
            {
                // the sync meets the same problem and says it; a Drive without the feed is looked at now and then
                if (ex.Failure == DriveFailure.NotFound)
                {
                    await Task.Delay(TimeSpan.FromMinutes(5), ct);
                    await db.DriveConnections.Where(c => c.Id == id && c.State == DriveState.Active).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsRequested, true), ct);
                    wake.Now();
                }
                else
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), ct);
                }
            }
        }
    }

    private async Task RunAndForgetAsync(long id, CancellationToken ct)
    {
        await Task.Yield(); // the run is known before it can end
        await RunOneAsync(id, ct);
        _running.TryRemove(id, out _);
        wake.Now();
    }

    /// <summary>Reads the changes of the Drive up to now and keeps the cursor: whether one of them concerns the notes, and the cursor.</summary>
    internal async Task<(bool Concerns, string Cursor)> LookAsync(NoteDb db, IDriveClient drive, DriveConnection connection, CancellationToken ct)
    {
        while (wake.IsRunning(connection.Id))
        {
            await Task.Delay(500, ct); // what a run writes in this moment is known when it is done
        }

        var rows = await db.DriveFiles.AsNoTracking().Where(f => f.ConnectionId == connection.Id).ToDictionaryAsync(f => f.ItemId, ct);
        var cursor = connection.Cursor;
        var concerns = false;
        for (var pages = 0; pages < 10_000; pages++)
        {
            var feed = await drive.ChangesAsync(cursor, ct);
            concerns |= feed.IsReset || feed.Gone.Any(item => item == connection.RootItemId || rows.GetValueOrDefault(item) is { IsGone: false }) || feed.Items.Any(Concerns);
            cursor = feed.Cursor;
            if (!feed.HasMore && !feed.IsReset)
            {
                break;
            }
        }

        await db.DriveConnections.Where(c => c.Id == connection.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Cursor, cursor), ct);
        return (concerns, cursor);

        bool Concerns(DriveEntry item)
            => rows.TryGetValue(item.Id, out var row)
                ? row.IsGone || item.Name != row.Name || item.ParentId != row.ParentItemId || (!item.IsFolder && item.Sha256 != row.Sha256)
                : (item.IsFolder || DriveSync.TypeOf(item.Name) is not null) && item.ParentId is { } parent && (parent == connection.RootItemId || rows.ContainsKey(parent));
    }

    /// <summary>The connections that have something to do now.</summary>
    internal async Task<List<long>> DueAsync(DateTime now, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NoteDb>();
        var due = new List<long>();
        var connections = await db.DriveConnections.AsNoTracking()
            .Where(c => (c.State == DriveState.Active || c.State == DriveState.Leaving) && (c.NextTryDate == null || c.NextTryDate <= now))
            .Select(c => new { c.Id, c.PersonId, c.State, c.IsRequested, c.SyncedDate, c.LastSyncDate, c.Failures }).ToListAsync(ct);
        foreach (var c in connections)
        {
            if (c.IsRequested || c.State == DriveState.Leaving || c.Failures > 0 || c.LastSyncDate <= now - Anyway)
            {
                due.Add(c.Id);
                continue;
            }

            var newest = await DriveSync.NewestAsync(db, c.PersonId, ct);
            if (newest <= (c.SyncedDate ?? DateTime.MinValue))
            {
                _waiting.TryRemove(c.Id, out _);
            }
            else if (newest <= now - Quiet || _waiting.GetOrAdd(c.Id, now) <= now - Latest)
            {
                due.Add(c.Id);
            }
        }

        return due;
    }

    /// <summary>One run of one connection, with everything that can go wrong written into it. Never throws.</summary>
    internal async Task RunOneAsync(long id, CancellationToken ct)
    {
        _waiting.TryRemove(id, out _);
        wake.Started(id);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NoteDb>();
            if (await db.DriveConnections.FirstOrDefaultAsync(c => c.Id == id, ct) is not { State: DriveState.Active or DriveState.Leaving } connection)
            {
                return;
            }

            // asked for once more while this runs: that is another run
            connection.IsRequested = false;
            await db.SaveChangesAsync(ct);
            if (await TryAsync(db, scope.ServiceProvider, connection, ct) is not { } trouble)
            {
                return;
            }

            // only when the person did not pause or end it meanwhile
            var failures = connection.Failures + 1;
            var next = DateTime.UtcNow.AddMinutes(RetryMinutes[Math.Min(failures, RetryMinutes.Length) - 1]);
            await db.DriveConnections.Where(c => c.Id == id && c.State == connection.State).ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Problem, trouble.Problem)
                .SetProperty(c => c.State, trouble.SignedOut ? DriveState.SignedOut : connection.State)
                .SetProperty(c => c.Failures, failures)
                .SetProperty(c => c.NextTryDate, next), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // MatNote stops: the next start goes on
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The sync of connection {Connection} ended with an error.", id);
        }
        finally
        {
            wake.Ended(id);
        }
    }

    private sealed record Trouble(DriveProblem Problem, bool SignedOut = false);

    private async Task<Trouble?> TryAsync(NoteDb db, IServiceProvider services, DriveConnection connection, CancellationToken ct)
    {
        var connections = services.GetRequiredService<DriveConnectionService>();
        if (connections.ClientOf(connection) is not { } drive)
        {
            return new Trouble(DriveProblem.None, SignedOut: true);
        }

        var leaving = connection.State == DriveState.Leaving;
        try
        {
            // what comes from the Drive is saved as a change of the person, made on the "device" Drive: the history of the notes works as for everything else
            var person = await db.People.AsNoTracking().FirstAsync(p => p.Id == connection.PersonId, ct);
            using var acting = ActingPerson.As(new NoteActor(person.Id, person.Username, person.DisplayName, false, NoteChannel.Device, Source));
            var result = await new DriveSync(db, drive, connection, services.GetRequiredService<NoteService>(), services.GetRequiredService<ProtectedNotes>(), services.GetRequiredService<FolderService>()).RunAsync(ct);
            logger.LogInformation("Connection {Connection}: {Created} files made, {Written} written, {Moved} moved, {Removed} removed; {Taken} changes taken over, {Conflicts} kept twice, {Unreadable} files not readable.",
                connection.Id, result.Created, result.Written, result.Moved, result.Removed, result.Taken, result.Conflicts, result.Unreadable);
            if (leaving)
            {
                await connections.EndAsync(connection, ct);
            }
            else if (connection.State == DriveState.Active)
            {
                await db.DriveConnections.Where(c => c.Id == connection.Id && c.State == DriveState.Active).ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Problem, DriveProblem.None).SetProperty(c => c.Failures, 0).SetProperty(c => c.NextTryDate, (DateTime?)null), ct);
            }

            return null;
        }
        catch (DriveException ex)
        {
            logger.LogInformation("Connection {Connection}: {Failure}. {Message}", connection.Id, ex.Failure, ex.Message);
            return ex.Failure switch
            {
                DriveFailure.SignedOut => new Trouble(DriveProblem.None, SignedOut: true),
                DriveFailure.Full => new Trouble(DriveProblem.Full),
                DriveFailure.Refused => new Trouble(DriveProblem.Refused),
                _ => new Trouble(DriveProblem.Unreachable),
            };
        }
        catch (DbUpdateException ex)
        {
            if (!await db.DriveConnections.AsNoTracking().AnyAsync(c => c.Id == connection.Id, ct))
            {
                return null; // the person ended the connection while this ran
            }

            logger.LogWarning(ex, "The sync of connection {Connection} could not write down what it did.", connection.Id);
            return new Trouble(DriveProblem.Unexpected);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The sync of connection {Connection} failed.", connection.Id);
            return new Trouble(DriveProblem.Unexpected);
        }
    }
}
