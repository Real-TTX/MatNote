using MatNote.Data;
using MatNote.Localization;
using MatNote.Services;
using MatNote.Services.Export;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatNote.Pages.Notes;

/// <summary>Downloads a note in the chosen format (with its attachments in a zip when asked). Linked notes are copied in only when the person may read them (<see cref="NoteResolver"/>).</summary>
public sealed class ExportModel(AccessService access, INoteExporter exporter) : PageModel
{
    public async Task<IActionResult> OnGetAsync(long id, ExportFormat format, bool linked = false, bool attachments = false, bool raw = false)
    {
        var (note, _) = await access.FindNoteAsync(id);
        if (note is null)
        {
            return NotFound();
        }

        if (raw)
        {
            // the note as it is kept (what dragging a note out of the list hands over): the html of a rich text note, the markdown, the plain text
            if (!Ui.IsText(note.Type))
            {
                return BadRequest(Text.T("Notes.Export.NoText"));
            }

            var (extension, type) = note.Type switch { NoteType.RichText => (".html", "text/html"), NoteType.Markdown => (".md", "text/markdown"), _ => (".txt", "text/plain") };
            return File(System.Text.Encoding.UTF8.GetBytes(note.Content ?? string.Empty), type + "; charset=utf-8", FileNames.WithExtension(note.Title, extension));
        }

        if (!exporter.FormatsFor(note.Type).Contains(format))
        {
            return BadRequest(Text.T("Notes.Export.WrongFormat"));
        }

        var result = await exporter.ExportAsync(note, format, new ExportOptions(linked, IncludeAttachments: attachments, Parameters: Parameters.FromQuery(Request.Query)), async noteId => (await access.FindNoteAsync(noteId)).Note, HttpContext.RequestAborted);
        return File(result.Data, result.ContentType, result.FileName);
    }
}
