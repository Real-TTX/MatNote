using MatNote.Data;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services;

/// <summary>
/// What MatNote keeps of a person, for the host's administration (how many notes, how many bytes) and for the deletion of an account: the numbers, never the
/// notes (an administrator never reads the notes of others).
/// </summary>
public sealed class PersonDataService(NoteDb db, PeopleService.Cache people)
{
    /// <summary>The number of notes of each of these people (people without notes are missing).</summary>
    public async Task<IReadOnlyDictionary<long, int>> NoteCountsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => ids.Count == 0
            ? new Dictionary<long, int>()
            : await db.Notes.Where(n => ids.Contains(n.OwnerId)).GroupBy(n => n.OwnerId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

    public Task<int> NoteCountAsync(long id, CancellationToken ct = default) => db.Notes.CountAsync(n => n.OwnerId == id, ct);

    /// <summary>The numbers of the whole installation: notes, and the bytes of files and attachments.</summary>
    public async Task<(int Notes, long FileBytes)> TotalsAsync(CancellationToken ct = default)
        => (await db.Notes.CountAsync(ct), await db.Notes.SumAsync(n => n.FileSize, ct) + await db.NoteAttachments.SumAsync(a => a.Size, ct));

    /// <summary>What a person keeps in MatNote (all people for null): the number of notes and folders, the bytes of texts, files and attachments, the last change.</summary>
    public async Task<(long Items, long Bytes, DateTime? LastChange)> UsageAsync(long? personId, CancellationToken ct = default)
    {
        var notes = db.Notes.IgnoreQueryFilters().Where(n => personId == null || n.OwnerId == personId);
        var items = await notes.LongCountAsync(ct) + await db.Folders.IgnoreQueryFilters().LongCountAsync(f => personId == null || f.OwnerId == personId, ct);
        var bytes = await notes.SumAsync(n => (long)n.Content.Length * 2 + n.FileSize, ct)
                    + await db.NoteAttachments.Where(a => notes.Any(n => n.Id == a.NoteId)).SumAsync(a => a.Size, ct);
        return (items, bytes, await notes.MaxAsync(n => (DateTime?)n.UpdateDate, ct));
    }

    /// <summary>
    /// Deletes everything of the person for good (a host's erasure of an account, GDPR Art. 17): their notes with files, versions, attachments and links, their
    /// folders, tags, shares made by them or with them, their moves and old keys, and the person.
    /// </summary>
    public async Task PurgeAsync(long id, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var notes = db.Notes.IgnoreQueryFilters().Where(n => n.OwnerId == id);
        await db.NoteLinks.Where(l => notes.Any(n => n.Id == l.SourceNoteId || n.Id == l.TargetNoteId)).ExecuteDeleteAsync(ct);
        await db.Shares.IgnoreQueryFilters().Where(s => s.OwnerId == id || s.SharedWithUserId == id || notes.Any(n => n.Id == s.NoteId)).ExecuteDeleteAsync(ct);
        await db.Shares.IgnoreQueryFilters().Where(s => s.FolderId != null && db.Folders.IgnoreQueryFilters().Any(f => f.Id == s.FolderId && f.OwnerId == id)).ExecuteDeleteAsync(ct);
        await notes.ExecuteDeleteAsync(ct);
        await db.Folders.IgnoreQueryFilters().Where(f => f.OwnerId == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.ParentId, (long?)null), ct);
        await db.Folders.IgnoreQueryFilters().Where(f => f.OwnerId == id).ExecuteDeleteAsync(ct);
        await db.Tags.IgnoreQueryFilters().Where(t => t.OwnerId == id).ExecuteDeleteAsync(ct);
        await db.NoteImports.Where(i => i.PersonId == id).ExecuteDeleteAsync(ct);
        await db.LegacyIds.Where(l => l.PersonId == id).ExecuteDeleteAsync(ct);
        await db.DriveConnections.Where(c => c.PersonId == id).ExecuteDeleteAsync(ct);
        await db.People.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        people.Forget(id);
    }

    /// <summary>
    /// The account of the person is deleted: their notes, folders and tags go into the trash (the housekeeping removes them for good after the days of the trash),
    /// and every share they made or that was made with them ends.
    /// </summary>
    public async Task EraseAsync(long id, CancellationToken ct = default)
    {
        // first the Drive: the notes that go now must not take the person's files there with them
        await db.DriveConnections.Where(c => c.PersonId == id).ExecuteDeleteAsync(ct);
        foreach (var note in await db.Notes.Where(n => n.OwnerId == id).ToListAsync(ct))
        {
            db.Notes.Remove(note);
        }

        foreach (var folder in await db.Folders.Where(f => f.OwnerId == id).ToListAsync(ct))
        {
            db.Folders.Remove(folder);
        }

        foreach (var tag in await db.Tags.Where(t => t.OwnerId == id).ToListAsync(ct))
        {
            db.Tags.Remove(tag);
        }

        foreach (var share in await db.Shares.Where(s => s.OwnerId == id || s.SharedWithUserId == id).ToListAsync(ct))
        {
            db.Shares.Remove(share);
        }

        await db.SaveChangesAsync(ct);
    }
}
