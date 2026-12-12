using MatNote.Data;
using MatNote.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatNote.Pages.Notes;

/// <summary>
/// What the browser of a protected note asks (js/protected.js, docs/CLOUD-MODULE.md 1.2), as JSON: the encrypted bytes (who may read the note), a new encrypted state
/// (who may edit it), protecting a Markdown or plain text note and removing the protection (the owner). The password and the text never come here – except the text
/// of a deliberate "Remove the protection". Every change carries the stamp of the state the page opened: a newer save of somebody else is never overwritten (409).
/// </summary>
public sealed class ProtectedModel(AccessService access, ProtectedNotes protectedNotes, NoteService notes, NoteLinks links) : PageModel
{
    [BindProperty(SupportsGet = true)] public long Id { get; set; }

    /// <summary>The encrypted note, base64.</summary>
    [BindProperty] public string Bytes { get; set; } = string.Empty;

    /// <summary>The text of a deliberate "Remove the protection".</summary>
    [BindProperty] public string Text { get; set; } = string.Empty;

    /// <summary>The stamp of the state the page opened (microseconds of the update date, as text).</summary>
    [BindProperty] public long Stamp { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var (note, level) = await access.FindNoteAsync(Id);
        if (note is null || note.Type != NoteType.Protected)
        {
            return NotFound();
        }

        var bytes = await protectedNotes.BytesAsync(note.Id);
        if (bytes is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new { bytes = Convert.ToBase64String(bytes), stamp = StampText(note), canEdit = level >= Access.Edit });
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        var (note, failure) = await FindAsync(Access.Edit);
        if (note is null)
        {
            return failure!;
        }

        if (Decode() is not { } bytes)
        {
            return Problem("The encrypted note is not readable.");
        }

        return Answer(note, await protectedNotes.SaveAsync(note, bytes, notes.MaxFileBytes), null);
    }

    public async Task<IActionResult> OnPostProtectAsync()
    {
        var (note, failure) = await FindAsync(Access.Owner);
        if (note is null)
        {
            return failure!;
        }

        if (Decode() is not { } bytes)
        {
            return Problem("The encrypted note is not readable.");
        }

        return Answer(note, await protectedNotes.ProtectAsync(note, bytes, notes.MaxFileBytes), links.To($"/Notes/View?id={note.Id}"));
    }

    public async Task<IActionResult> OnPostUnprotectAsync()
    {
        var (note, failure) = await FindAsync(Access.Owner);
        if (note is null)
        {
            return failure!;
        }

        return Answer(note, await protectedNotes.UnprotectAsync(note, Text.Replace("\r\n", "\n", StringComparison.Ordinal)), links.To($"/Notes/Edit?id={note.Id}"));
    }

    /// <summary>The note with at least this right, unchanged since the page opened it; else the answer to give.</summary>
    private async Task<(Note? Note, IActionResult? Failure)> FindAsync(Access needed)
    {
        var (note, level) = await access.FindNoteAsync(Id, needed, track: true);
        if (note is null || level < needed)
        {
            return (null, NotFound());
        }

        if (ProtectedNotes.StampOf(note) != Stamp)
        {
            return (null, new JsonResult(new
            {
                ok = false,
                conflict = true,
                error = note.Type == NoteType.Protected
                    ? "This note was changed somewhere else in the meantime. Nothing was saved: copy your text, then reload the note."
                    : "This note was changed somewhere else in the meantime. Reload it before you protect it.",
            }) { StatusCode = StatusCodes.Status409Conflict });
        }

        return (note, null);
    }

    private static IActionResult Answer(Note note, string? problem, string? next)
        => problem is not null ? Problem(problem) : new JsonResult(new { ok = true, stamp = StampText(note), url = next });

    private byte[]? Decode()
    {
        try
        {
            return Convert.FromBase64String(Bytes);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string StampText(Note note) => ProtectedNotes.StampOf(note).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static JsonResult Problem(string message) => new(new { ok = false, error = message }) { StatusCode = StatusCodes.Status422UnprocessableEntity };
}
