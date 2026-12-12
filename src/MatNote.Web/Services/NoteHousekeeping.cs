using MatNote.Data;
using MatNote.Hosting;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services;

/// <summary>What was deleted and has been in the trash longer than the host's limit (<see cref="NoteLimits.TrashDays"/>) goes for good. The host runs it now and then.</summary>
public sealed class NoteHousekeeping(NoteDb db, INoteHost host)
{
    /// <summary>The counts of one run.</summary>
    public sealed record Result(int Notes, int Folders, int Tags, int Shares);

    public async Task<Result> RunOnceAsync(CancellationToken ct = default)
    {
        var limit = DateTime.UtcNow.AddDays(-Math.Max(1, host.Limits.TrashDays));
        var notes = await db.Notes.IgnoreQueryFilters().Where(n => n.UpdateState == SoftEntity.Deleted && n.UpdateDate < limit).ExecuteDeleteAsync(ct);
        var shares = await db.Shares.IgnoreQueryFilters().Where(s => s.UpdateState == SoftEntity.Deleted && s.UpdateDate < limit).ExecuteDeleteAsync(ct);
        await db.NoteLinks.Where(l => !db.Notes.IgnoreQueryFilters().Any(n => n.Id == l.SourceNoteId) || !db.Notes.IgnoreQueryFilters().Any(n => n.Id == l.TargetNoteId)).ExecuteDeleteAsync(ct);

        // what was deleted with its owner or its folder goes too, once nothing refers to it any more (folders from the bottom up)
        var folders = 0;
        for (var pass = 0; pass < FolderService.MaxDepth + 2; pass++)
        {
            var removed = await db.Folders.IgnoreQueryFilters()
                .Where(f => f.UpdateState == SoftEntity.Deleted && f.UpdateDate < limit
                            && !db.Folders.IgnoreQueryFilters().Any(c => c.ParentId == f.Id) && !db.Notes.IgnoreQueryFilters().Any(n => n.FolderId == f.Id))
                .ExecuteDeleteAsync(ct);
            folders += removed;
            if (removed == 0)
            {
                break;
            }
        }

        var tags = await db.Tags.IgnoreQueryFilters().Where(t => t.UpdateState == SoftEntity.Deleted && t.UpdateDate < limit).ExecuteDeleteAsync(ct);

        // the old keys of moved notes are answered for 90 days (docs/CLOUD-MODULE.md 1.4)
        var keyLimit = DateTime.UtcNow - NoteImportService.LegacyIdLife;
        await db.LegacyIds.Where(l => l.CreateDate < keyLimit).ExecuteDeleteAsync(ct);
        return new Result(notes, folders, tags, shares);
    }

    /// <summary>Of these people, the ones that still own a note or a folder (also in the trash): their account must not go for good yet.</summary>
    public async Task<IReadOnlySet<long>> StillOwningAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
        {
            return new HashSet<long>();
        }

        var owners = await db.Notes.IgnoreQueryFilters().Where(n => ids.Contains(n.OwnerId)).Select(n => n.OwnerId)
            .Union(db.Folders.IgnoreQueryFilters().Where(f => ids.Contains(f.OwnerId)).Select(f => f.OwnerId))
            .ToListAsync(ct);
        return owners.ToHashSet();
    }
}
