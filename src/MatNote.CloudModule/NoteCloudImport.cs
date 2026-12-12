using MatCloud.Modules;
using MatNote.Services;

namespace MatNote.CloudModule;

/// <summary>
/// Moves the notes of MatCloud's old module Note (the general sync of the app <c>note</c>: <c>folders</c>, <c>notes</c>) into MatNote, once per account
/// (docs/CLOUD-MODULE.md 1.4). It reads them under the lock of the account's stream (<see cref="IGeneralSync.ChangeAsync"/>), so no device pushes in between,
/// hands them to MatNote's <see cref="NoteImportService"/> (one transaction, the old keys kept 90 days) and writes nothing back: the old items stay as they are,
/// read by nobody (the module keeps no collection of the general sync), until the module's housekeeping removes them after 90 days. It runs at the first visit
/// of an account (page, device or the live list), because the contract names no list of the accounts with items; a failure is logged and tried again.
/// </summary>
public sealed class NoteCloudImport(IGeneralSync sync, NoteImportService imports, ILogger<NoteCloudImport> logger)
{
    public const string Notes = "notes";

    public const string Folders = "folders";

    /// <summary>How long the old items stay after the move.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(90);

    public async Task RunAsync(Actor actor, CancellationToken ct)
    {
        if (await imports.DoneAsync(actor.UserId, NoteImportService.MatCloudNote, ct))
        {
            return;
        }

        try
        {
            // the move is the account's, not the device's that happened to come first: the module reads as the account (a device of an app without a general
            // sync may not read it)
            var account = new Actor(actor.UserId, actor.IsAdmin);
            NoteImportResult? result = null;
            await sync.ChangeAsync(account, NoteModule.Id, async () =>
            {
                var folders = await sync.ItemsAsync(account, NoteModule.Id, Folders, ct);
                var notes = await sync.ItemsAsync(account, NoteModule.Id, Notes, ct);
                result = await imports.ImportAsync(actor.UserId, NoteImportService.MatCloudNote, [.. folders.Select(Item)], [.. notes.Select(Item)], ct);
                return [];
            }, ct);

            if (result is { Ran: true } r)
            {
                logger.LogInformation("MatNote: the notes of account {Account} moved into MatNote: {Notes} notes ({Protected} protected), {Folders} folders, {Skipped} skipped, {Cut} cut",
                    actor.UserId, r.Notes, r.Protected, r.Folders, r.Skipped, r.Cut);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "MatNote: moving the notes of account {Account} failed; it is tried again at the next visit", actor.UserId);
        }
    }

    /// <summary>Removes the old items of the accounts whose notes moved more than 90 days ago.</summary>
    public async Task<int> RemoveOldItemsAsync(CancellationToken ct)
    {
        var people = await imports.SourcesToRemoveAsync(NoteImportService.MatCloudNote, Keep, ct);
        foreach (var person in people)
        {
            await sync.DeleteAsync(person, NoteModule.Id, ct);
            await imports.MarkSourceRemovedAsync(person, NoteImportService.MatCloudNote, ct);
        }

        return people.Count;
    }

    public static NoteImportItem Item(SyncEntry entry) => new(entry.Key, entry.Data, entry.UpdatedAt.UtcDateTime, entry.IsDeleted);
}
