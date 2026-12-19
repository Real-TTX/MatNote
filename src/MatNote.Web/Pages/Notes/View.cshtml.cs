using MatNote.Data;
using MatNote.Hosting;
using MatNote.Localization;
using MatNote.Services;
using MatNote.Services.Drive;
using MatNote.Services.Export;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Pages.Notes;

public sealed record LinkedNote(long Id, string Title, NoteType Type);

/// <summary>A note on a page: its text or file, what it links to, what links to it, and the actions (edit, copy, export, share, favorite).</summary>
public sealed class ViewModel(NoteDb db, CurrentPerson me, AccessService access, INotePreview preview, INoteExporter exporter, FolderService folders, AttachmentService attachments, MarkdownConversionService conversion,
    NoteAddresses addresses, DriveConnectionService drive) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long Id { get; set; }

    public Note Note { get; private set; } = null!;

    public Access Access { get; private set; }

    /// <summary>The text of the note as HTML (safe), or <c>null</c> for a file.</summary>
    public string? BodyHtml { get; private set; }

    /// <summary>The preview of a Word or Excel file as HTML (safe).</summary>
    public string? FileHtml { get; private set; }

    public string OwnerName { get; private set; } = string.Empty;

    public string? FolderName { get; private set; }

    public List<TagView> Tags { get; private set; } = [];

    public List<LinkedNote> LinksTo { get; private set; } = [];

    public List<LinkedNote> LinkedFrom { get; private set; } = [];

    public IReadOnlyList<ExportFormat> Formats { get; private set; } = [];

    public IReadOnlyList<AttachmentView> Attachments { get; private set; } = [];

    public const string InlineCookie = "mn.inline";

    /// <summary>The note links to other notes (a text note).</summary>
    public bool HasLinks { get; private set; }

    /// <summary>The linked notes are shown inside the text, where the export would put them (the button of the ribbon; remembered in the cookie <c>mn.inline</c>).</summary>
    public bool Inline { get; private set; }

    public bool IsOwner => Access == Access.Owner;

    /// <summary>The note is a file on the person's Drive.</summary>
    public bool IsOnDrive { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var (note, level) = await access.FindNoteAsync(Id);
        if (note is null)
        {
            return NotFound();
        }

        var want = Request.Query["inline"].ToString();
        if (want is "1" or "0")
        {
            Response.Cookies.Append(InlineCookie, want, new CookieOptions { MaxAge = TimeSpan.FromDays(365), SameSite = SameSiteMode.Lax, Secure = Request.IsHttps, HttpOnly = true, IsEssential = true });
        }
        else
        {
            want = Request.Cookies[InlineCookie] ?? "0";
        }

        await FillAsync(note, level, want == "1");
        return Page();
    }

    public async Task<IActionResult> OnPostFavoriteAsync()
    {
        var (note, level) = await access.FindNoteAsync(Id, Access.Owner, track: true);
        if (note is null || level != Access.Owner)
        {
            return NotFound();
        }

        note.IsFavorite = !note.IsFavorite;
        await db.SaveChangesAsync();
        Flash(note.IsFavorite ? Text.T("Notes.View.Favorited") : Text.T("Notes.View.Unfavorited"));
        return RedirectToPage(new { id = Id, embed = EmbedValue });
    }

    /// <summary>"Convert to Markdown" (docs/CLOUD-MODULE.md 6.4): the owner's rich text note becomes a Markdown note; the rich text stays in its history.</summary>
    public async Task<IActionResult> OnPostConvertMarkdownAsync()
    {
        if (!await conversion.ConvertNoteAsync(Id))
        {
            return NotFound();
        }

        Flash(Text.T("Notes.View.ToMarkdown.Done"));
        return RedirectToPage(new { id = Id, embed = EmbedValue });
    }

    private async Task FillAsync(Note note, Access level, bool inline = false)
    {
        Note = note;
        ViewData["NoteId"] = note.Id;
        Access = level;
        OwnerName = await db.People.AsNoTracking().Where(u => u.Id == note.OwnerId).Select(u => u.DisplayName).FirstOrDefaultAsync() ?? string.Empty;

        if (Ui.IsText(note.Type))
        {
            HasLinks = preview.ExtractLinks(note).Count > 0;
            Inline = inline && HasLinks;
            BodyHtml = Inline
                ? await preview.RenderWithLinkedAsync(note, async linked => (await access.FindNoteAsync(linked)).Note, id => To($"/Notes/View?id={id}{EmbedQuery}"), HttpContext.RequestAborted)
                : preview.RenderText(note, id => To($"/Notes/View?id={id}"));
        }
        else if (note.Type is NoteType.Docx or NoteType.Xlsx)
        {
            FileHtml = await preview.RenderFileAsync(note);
        }

        Formats = exporter.FormatsFor(note.Type);
        Attachments = await attachments.ListAsync(note.Id);

        if (IsOwner)
        {
            IsOnDrive = addresses.DriveConnections && await drive.HasFileAsync(me.RequiredId, note.Id, HttpContext.RequestAborted);
            Tags = await db.NoteTags.AsNoTracking().Where(nt => nt.NoteId == note.Id).OrderBy(nt => nt.Tag!.Name).Select(nt => new TagView(nt.Tag!.Name, nt.Tag.Color, nt.TagId)).ToListAsync();
            if (note.FolderId is { } folderId)
            {
                var path = await folders.PathAsync(folderId, me.RequiredId);
                FolderName = string.Join(" / ", path.Select(p => p.Name));
                ViewData["ActiveFolder"] = folderId;
            }
        }

        var visible = await access.VisibleNotesAsync();
        LinksTo = await visible.Where(n => db.NoteLinks.Any(l => l.SourceNoteId == note.Id && l.TargetNoteId == n.Id))
            .OrderBy(n => n.Title).Select(n => new LinkedNote(n.Id, n.Title, n.Type)).ToListAsync();
        LinkedFrom = await visible.Where(n => db.NoteLinks.Any(l => l.TargetNoteId == note.Id && l.SourceNoteId == n.Id))
            .OrderBy(n => n.Title).Select(n => new LinkedNote(n.Id, n.Title, n.Type)).ToListAsync();

        ViewData["Title"] = note.Title;
        ViewData["ActiveNav"] = IsOwner ? "all" : "shares";
        var crumbs = new List<(string, string?)> { (Text.T("Notes.Notes"), "/Notes") };
        if (IsOwner && note.FolderId is { } f)
        {
            var path = await folders.PathAsync(f, me.RequiredId);
            crumbs.AddRange(path.Select(p => (p.Name, (string?)$"/Notes?folder={p.Id}")));
        }

        crumbs.Add((note.Title, null));
        Crumbs(crumbs.ToArray());
    }

    public static string FormatName(ExportFormat format) => format switch
    {
        ExportFormat.Original => Text.T("Notes.Format.Original"),
        ExportFormat.Txt => Text.T("Notes.Format.Txt"),
        ExportFormat.Markdown => Text.T("Notes.Format.Markdown"),
        ExportFormat.Html => Text.T("Notes.Format.Html"),
        ExportFormat.Rtf => Text.T("Notes.Format.Rtf"),
        ExportFormat.Docx => Text.T("Notes.Format.Docx"),
        ExportFormat.Pdf => Text.T("Notes.Format.Pdf"),
        ExportFormat.Csv => Text.T("Notes.Format.Csv"),
        ExportFormat.Json => Text.T("Notes.Format.Json"),
        _ => format.ToString(),
    };
}
