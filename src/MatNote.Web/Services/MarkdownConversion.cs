using MatNote.Data;
using MatNote.Services.Export;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services;

/// <summary>What a conversion of a folder did: the rich text notes it made Markdown, and the notes of other types it left as they were.</summary>
public sealed record ConversionResult(int Converted, int Left);

/// <summary>
/// "Convert to Markdown" (docs/CLOUD-MODULE.md 6.4, decision D9): a rich text note becomes a Markdown note, alone or with every rich text note of a folder and its
/// subfolders, so the desktop app has it as a <c>.md</c> file. Only the owner converts. The text goes through the export's document model (the same as the
/// <c>.md</c> export) with the links to other notes kept as <c>[Title](note:42)</c>; the note keeps its id, title, folder, tags, shares and attachments, and the
/// rich text it had is kept as a version "before the conversion", so putting it back makes the note rich text again. Rich text in MatNote holds only what
/// <see cref="NoteSanitizer"/> lets through (headings, bold, italic, strike, lists, quotes, code, links, tables, rules), and all of it has a Markdown form;
/// underline, which Markdown lacks, stays as <c>&lt;u&gt;</c>, which Markdown notes show.
/// </summary>
public sealed class MarkdownConversionService(NoteDb db, CurrentPerson me, AccessService access, NoteService notes, NoteVersionService versions)
{
    /// <summary>The Markdown of a rich text (sanitized HTML), with note links as <c>[Title](note:42)</c>.</summary>
    public static string ToMarkdown(string html)
    {
        var markdown = DocMarkdown.Render(new Doc(string.Empty, HtmlToDoc.Parse(html ?? string.Empty), ShowTitle: false), noteLinks: true);
        return string.IsNullOrWhiteSpace(markdown) ? string.Empty : markdown;
    }

    /// <summary>Converts the person's own rich text note; false when it is not theirs or not rich text.</summary>
    public async Task<bool> ConvertNoteAsync(long noteId)
    {
        var (note, level) = await access.FindNoteAsync(noteId, Access.Owner, track: true);
        if (note is null || level != Access.Owner || note.Type != NoteType.RichText)
        {
            return false;
        }

        await ConvertAsync(note);
        return true;
    }

    /// <summary>Converts every rich text note of the person's own folder and its subfolders; null when the folder is not theirs.</summary>
    public async Task<ConversionResult?> ConvertFolderAsync(long folderId)
    {
        var (folder, level) = await access.FindFolderAsync(folderId, Access.Owner);
        if (folder is null || level != Access.Owner)
        {
            return null;
        }

        var id = me.RequiredId;
        var all = await db.Folders.AsNoTracking().Where(f => f.OwnerId == id).Select(f => new FolderRef(f.Id, f.ParentId)).ToListAsync();
        var tree = FolderTree.SelfAndDescendants(all, folderId).ToList();
        var inside = await db.Notes.Where(n => n.OwnerId == id && n.FolderId != null && tree.Contains(n.FolderId.Value)).OrderBy(n => n.Id).ToListAsync();
        var converted = 0;
        foreach (var note in inside.Where(n => n.Type == NoteType.RichText))
        {
            await ConvertAsync(note);
            converted++;
        }

        return new ConversionResult(converted, inside.Count - converted);
    }

    /// <summary>Converts every rich text note of the person, in every folder and in none.</summary>
    public async Task<ConversionResult> ConvertAllAsync()
    {
        var id = me.RequiredId;
        var mine = await db.Notes.Where(n => n.OwnerId == id).OrderBy(n => n.Id).Select(n => new { n.Id, n.Type }).ToListAsync();
        var converted = 0;
        foreach (var noteId in mine.Where(n => n.Type == NoteType.RichText).Select(n => n.Id))
        {
            converted += await ConvertNoteAsync(noteId) ? 1 : 0;
        }

        return new ConversionResult(converted, mine.Count - converted);
    }

    /// <summary>How many rich text notes a conversion of the person's folder (with its subfolders) would change.</summary>
    public async Task<int> CountInFolderAsync(long folderId)
    {
        var id = me.RequiredId;
        var all = await db.Folders.AsNoTracking().Where(f => f.OwnerId == id).Select(f => new FolderRef(f.Id, f.ParentId)).ToListAsync();
        if (all.All(f => f.Id != folderId))
        {
            return 0;
        }

        var tree = FolderTree.SelfAndDescendants(all, folderId).ToList();
        return await db.Notes.CountAsync(n => n.OwnerId == id && n.Type == NoteType.RichText && n.FolderId != null && tree.Contains(n.FolderId.Value));
    }

    private async Task ConvertAsync(Note note)
    {
        await versions.KeepBeforeConversionAsync(note);
        note.Content = ToMarkdown(note.Content);
        note.Type = NoteType.Markdown;
        await notes.SaveAsync(note, null, null);
    }
}
