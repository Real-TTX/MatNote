using MatNote.Data;
using MatNote.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Pages.Notes;

/// <summary>
/// The search of the dialogs "Link to a note" (the editor) and "Add to a note": JSON with the notes the person may see, or with <c>mine</c> their own text notes (never more than twenty).
/// Each note says where it is linked already, so that a list shows what is in use: <c>linked</c> = how many other notes link to it and <c>linkedIn</c> = the titles of the first
/// three (only notes the person may see, never <c>exclude</c>: the note that is written); with <c>mine</c> <c>contains</c> = the note links to <c>exclude</c> already.
/// </summary>
public sealed class LookupModel(AppDbContext db, AccessService access, CurrentUser me) : PageModel
{
    private const int TitlesShown = 3;

    public async Task<IActionResult> OnGetAsync(string? q, long? exclude, bool mine = false)
    {
        var userId = me.RequiredId;
        var visible = await access.VisibleNotesAsync();
        var notes = visible;
        if (exclude is { } self)
        {
            notes = notes.Where(n => n.Id != self);
        }

        if (mine)
        {
            // the notes a person can add a link to: their own text notes ("Add to a note")
            notes = notes.Where(n => n.OwnerId == userId && (n.Type == NoteType.RichText || n.Type == NoteType.PlainText || n.Type == NoteType.Markdown));
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = "%" + q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            notes = notes.Where(n => EF.Functions.ILike(n.Title, pattern));
        }

        var items = await notes.OrderByDescending(n => n.UpdateDate).Take(20)
            .Select(n => new { n.Id, n.Title, n.Type, Folder = n.Folder != null && n.OwnerId == userId ? n.Folder.Name : null })
            .ToListAsync();
        var ids = items.Select(n => n.Id).ToList();

        // who links to these notes: only sources the person may see (another person's private note never shows), and not the note that is written (the editor knows its own text better)
        var sources = exclude is { } current ? visible.Where(n => n.Id != current) : visible;
        var links = ids.Count == 0 ? [] : await db.NoteLinks.AsNoTracking()
            .Where(l => ids.Contains(l.TargetNoteId))
            .Join(sources, l => l.SourceNoteId, n => n.Id, (l, n) => new { l.TargetNoteId, n.Title, n.UpdateDate })
            .ToListAsync();
        var byTarget = links.ToLookup(l => l.TargetNoteId);

        var contains = new HashSet<long>();
        if (mine && exclude is { } added && ids.Count > 0)
        {
            contains = (await db.NoteLinks.AsNoTracking().Where(l => l.TargetNoteId == added && ids.Contains(l.SourceNoteId)).Select(l => l.SourceNoteId).ToListAsync()).ToHashSet();
        }

        return new JsonResult(items.Select(n => new
        {
            id = n.Id,
            title = n.Title,
            icon = Ui.TypeIcon(n.Type),
            folder = n.Folder,
            linked = byTarget[n.Id].Count(),
            linkedIn = byTarget[n.Id].OrderByDescending(l => l.UpdateDate).Select(l => l.Title).Take(TitlesShown).ToList(),
            contains = contains.Contains(n.Id),
        }));
    }
}
