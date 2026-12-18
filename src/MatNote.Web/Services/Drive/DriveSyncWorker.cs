using System.Collections.Concurrent;
using MatNote.Data;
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
/// version of each. What is asked for goes at once. A Drive that does not answer is tried again after 1, 5, 15, then every 60 minutes; the notes work as always meanwhile.
/// </summary>
public sealed class DriveSyncWorker(IServiceScopeFactory scopes, DriveWake wake, ILogger<DriveSyncWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Latest = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(15);
    private static readonly int[] RetryMinutes = [1, 5, 15, 60];

    /// <summary>How many Drives are written at the same time.</summary>
    private const int AtOnce = 4;

    private readonly ConcurrentDictionary<long, DateTime> _waiting = new();
    private readonly ConcurrentDictionary<long, Task> _running = new();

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

        await Task.WhenAll(_running.Values);
    }

    private async Task RunAndForgetAsync(long id, CancellationToken ct)
    {
        await Task.Yield(); // the run is known before it can end
        await RunOneAsync(id, ct);
        _running.TryRemove(id, out _);
        wake.Now();
    }

    /// <summary>The connections that have something to do now.</summary>
    internal async Task<List<long>> DueAsync(DateTime now, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NoteDb>();
        var due = new List<long>();
        var connections = await db.DriveConnections.AsNoTracking()
            .Where(c => (c.State == DriveState.Active || c.State == DriveState.Leaving) && (c.NextTryDate == null || c.NextTryDate <= now))
            .Select(c => new { c.Id, c.PersonId, c.State, c.IsRequested, c.SyncedDate, c.Failures }).ToListAsync(ct);
        foreach (var c in connections)
        {
            if (c.IsRequested || c.State == DriveState.Leaving || c.Failures > 0)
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
            if (await TryAsync(db, scope.ServiceProvider.GetRequiredService<DriveConnectionService>(), connection, ct) is not { } trouble)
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

    private async Task<Trouble?> TryAsync(NoteDb db, DriveConnectionService connections, DriveConnection connection, CancellationToken ct)
    {
        if (connections.ClientOf(connection) is not { } drive)
        {
            return new Trouble(DriveProblem.None, SignedOut: true);
        }

        var leaving = connection.State == DriveState.Leaving;
        try
        {
            var result = await new DriveSync(db, drive, connection).RunAsync(ct);
            logger.LogInformation("Connection {Connection}: {Created} files made, {Written} written, {Moved} moved, {Removed} removed, {Kept} changed on the Drive and kept.",
                connection.Id, result.Created, result.Written, result.Moved, result.Removed, result.Kept);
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
