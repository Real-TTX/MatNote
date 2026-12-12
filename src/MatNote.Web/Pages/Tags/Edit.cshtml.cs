using MatNote.Data;
using MatNote.Localization;
using MatNote.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Pages.Tags;

/// <summary>Create or change a tag. Delete is here, not in the list (LIST-08).</summary>
public sealed class EditModel(NoteDb db, CurrentPerson me) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string Color { get; set; } = string.Empty;

    public bool IsNew => Id is null;

    public int NoteCount { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (Id is not null)
        {
            var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(t => t.Id == Id && t.OwnerId == me.RequiredId);
            if (tag is null)
            {
                return NotFound();
            }

            Name = tag.Name;
            Color = tag.Color ?? string.Empty;
            NoteCount = await db.NoteTags.CountAsync(nt => nt.TagId == tag.Id);
        }

        Prepare();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var owner = me.RequiredId;
        Tag? tag = null;
        if (Id is not null)
        {
            tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == Id && t.OwnerId == owner);
            if (tag is null)
            {
                return NotFound();
            }
        }

        Name = Name.Trim();
        if (Name.Length == 0)
        {
            ModelState.AddModelError(nameof(Name), Text.T("Tags.Edit.NameRequired"));
        }
        else if (Name.Length > 60)
        {
            ModelState.AddModelError(nameof(Name), Text.T("Tags.Edit.NameTooLong"));
        }
        else if (await db.Tags.AnyAsync(t => t.OwnerId == owner && t.Id != Id && EF.Functions.ILike(t.Name, Name.Replace("%", "\\%").Replace("_", "\\_"))))
        {
            ModelState.AddModelError(nameof(Name), Text.T("Tags.Edit.NameTaken"));
        }

        if (Color.Length > 0 && !Ui.IsColour(Color))
        {
            ModelState.AddModelError(nameof(Color), Text.T("Tags.Edit.ChooseColour"));
        }

        if (!ModelState.IsValid)
        {
            Prepare();
            return Page();
        }

        if (tag is null)
        {
            tag = new Tag { OwnerId = owner };
            db.Tags.Add(tag);
        }

        tag.Name = Name;
        tag.Color = Color.Length == 0 ? null : Color.ToLowerInvariant();
        await db.SaveChangesAsync();
        Flash(Text.T("Tags.Edit.Saved", tag.Name));
        return RedirectToPage("Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == Id && t.OwnerId == me.RequiredId);
        if (tag is null)
        {
            return NotFound();
        }

        // the tag leaves the notes; the notes stay
        await db.NoteTags.Where(nt => nt.TagId == tag.Id).ExecuteDeleteAsync();
        db.Tags.Remove(tag);
        await db.SaveChangesAsync();
        Flash(Text.T("Tags.Edit.Deleted", tag.Name));
        return RedirectToPage("Index");
    }

    private void Prepare()
    {
        ViewData["Title"] = IsNew ? Text.T("Tags.New") : Text.T("Tags.Edit.Title");
        Crumbs((Text.T("Common.Tags"), "/Tags"), (IsNew ? Text.T("Tags.New") : Name, null));
    }
}
