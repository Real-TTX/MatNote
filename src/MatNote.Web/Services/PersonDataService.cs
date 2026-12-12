using MatNote.Data;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services;

/// <summary>
/// What MatNote keeps of a person, for the host's administration (how many notes, how many bytes) and for the deletion of an account: the numbers, never the
/// notes (an administrator never reads the notes of others).
/// </summary>
public sealed class PersonDataService(NoteDb db)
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

    /// <summary>
    /// The account of the person is deleted: their notes, folders and tags go into the trash (the housekeeping removes them for good after the days of the trash),
    /// and every share they made or that was made with them ends.
    /// </summary>
    public async Task EraseAsync(long id, CancellationToken ct = default)
    {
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
