using MatNote.Controls;
using MatNote.Data;
using MatNote.Localization;
using MatNote.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Pages.Shares;

public sealed record ShareListItem(long Id, ShareKind Kind, string? WithUser, string? WithName, SharePermission Permission, DateTime? Expires, bool HasPassword, string? Label = null, string? Url = null, int Views = 0);

/// <summary>
/// Share a note or a folder (everything inside it) with one user or with anyone who has the link, or change or stop an existing share. Only the owner can.
/// A user is found by the exact user name: there is no list of users to choose from (nobody sees who else uses the app).
/// </summary>
public sealed class EditModel(NoteDb db, CurrentPerson me, AccessService access, ShareService shares) : AppPageModel
{
    public static Choice[] Kinds => [new("Link", Text.T("Shares.AnyoneWithLink"), Text.T("Shares.Edit.Kind.Link.Hint")), new("User", Text.T("Shares.Edit.Kind.User"), Text.T("Shares.Edit.Kind.User.Hint"))];

    public static Choice[] Permissions => [new("Read", Text.T("Shares.Read"), Text.T("Shares.Edit.Permission.Read.Hint")), new("Edit", Text.T("Shares.ReadEdit"), Text.T("Shares.Edit.Permission.Edit.Hint"))];

    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty(SupportsGet = true)] public long? NoteId { get; set; }

    [BindProperty(SupportsGet = true)] public long? FolderId { get; set; }

    [BindProperty] public string Kind { get; set; } = "Link";

    [BindProperty] public string UserName { get; set; } = string.Empty;

    [BindProperty] public string Permission { get; set; } = "Read";

    /// <summary>The last day the share works (a date), empty for no end.</summary>
    [BindProperty] public string Until { get; set; } = string.Empty;

    [BindProperty] public string Password { get; set; } = string.Empty;

    [BindProperty] public bool RemovePassword { get; set; }

    [BindProperty] public bool AllowExport { get; set; } = true;

    [BindProperty] public string Label { get; set; } = string.Empty;

    public bool IsNew => Id is null;

    public string ItemName { get; private set; } = string.Empty;

    public string ItemKind { get; private set; } = string.Empty;

    public string ItemIcon { get; private set; } = "file-text";

    public string BackUrl { get; private set; } = string.Empty;

    public string? LinkUrl { get; private set; }

    public bool HasPassword { get; private set; }

    public bool KindIsFixed => !IsNew;

    public List<ShareListItem> Others { get; private set; } = [];

    /// <summary>How many links without an account this note or folder has (a note can have as many as the owner wants, each with its own password and end date).</summary>
    public int LinkCount { get; private set; }

    /// <summary>The address of the form for one more share of the same note or folder.</summary>
    public string NewShareUrl => To((NoteId is { } n ? $"/Shares/Edit?noteId={n}" : $"/Shares/Edit?folderId={FolderId}") + EmbedQuery);

    public async Task<IActionResult> OnGetAsync()
    {
        var (found, share) = await LoadTargetAsync(track: false);
        if (!found)
        {
            return NotFound();
        }

        if (share is not null)
        {
            Kind = share.Kind.ToString();
            Permission = share.Permission.ToString();
            AllowExport = share.AllowExport;
            Label = share.Label ?? string.Empty;
            HasPassword = share.PasswordHash is not null;
            Until = shares.UntilOf(share) ?? string.Empty;
            if (share.SharedWithUserId is { } uid)
            {
                UserName = await db.People.AsNoTracking().Where(u => u.Id == uid).Select(u => u.Username).FirstOrDefaultAsync() ?? string.Empty;
            }

            if (share.Kind == ShareKind.Link)
            {
                LinkUrl = shares.LinkUrl(RequestRoot, share);
            }
        }

        await PrepareAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var (found, share) = await LoadTargetAsync(track: true);
        if (!found)
        {
            return NotFound();
        }

        var kind = IsNew ? (Kind == "User" ? ShareKind.User : ShareKind.Link) : share!.Kind;
        var request = new ShareRequest(kind, UserName, Permission == "Edit", Until, Password, RemovePassword, AllowExport, Label);
        var outcome = await shares.SaveAsync(me.RequiredId, share, NoteId, FolderId, request, HttpContext.RequestAborted);
        if (!outcome.Ok)
        {
            foreach (var (field, message) in outcome.Errors)
            {
                ModelState.AddModelError(field, message);
            }

            HasPassword = share?.PasswordHash is not null;
            if (share is { Kind: ShareKind.Link })
            {
                LinkUrl = shares.LinkUrl(RequestRoot, share);
            }

            await PrepareAsync();
            return Page();
        }

        share = outcome.Share!;
        var target = outcome.Person;
        if (kind == ShareKind.Link)
        {
            Flash(IsNew ? Text.T("Shares.Edit.LinkReady") : Text.T("Shares.Edit.Saved"));
            return RedirectToPage(new { id = share.Id, embed = EmbedValue });
        }

        Flash(IsNew ? Text.T("Shares.Edit.SharedWithNamed", target!.DisplayName) : Text.T("Shares.Edit.Saved"));
        return AfterChange(share);
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is not { } id || await shares.StopAsync(me.RequiredId, id, HttpContext.RequestAborted) is not { } share)
        {
            return NotFound();
        }

        Flash(Text.T("Shares.Edit.Stopped"));
        return AfterChange(share);
    }

    /// <summary>After a user share or a stop: in the note pane back to the sharing tab of the note, otherwise the list of the shares.</summary>
    private IActionResult AfterChange(Share share) => Embed && share.NoteId is { } note ? RedirectToPage("Edit", new { noteId = note, embed = 1 }) : RedirectToPage("Mine");

    /// <summary>Finds what is shared (a new share: the note or folder from the address; an existing one: from the share). Only the owner may share.</summary>
    private async Task<(bool Found, Share? Share)> LoadTargetAsync(bool track)
    {
        Share? share = null;
        if (Id is { } id)
        {
            share = await (track ? db.Shares : db.Shares.AsNoTracking()).FirstOrDefaultAsync(s => s.Id == id && s.OwnerId == me.RequiredId);
            if (share is null)
            {
                return (false, null);
            }

            NoteId = share.NoteId;
            FolderId = share.FolderId;
        }

        if (NoteId is { } noteId)
        {
            var (note, level) = await access.FindNoteAsync(noteId, Access.Owner);
            if (note is null || level != Access.Owner)
            {
                return (false, null);
            }

            ItemName = note.Title;
            ItemKind = Ui.TypeName(note.Type);
            ItemIcon = Ui.TypeIcon(note.Type);
            BackUrl = To(Embed ? (IsNew ? $"/Notes/View?id={note.Id}&embed=1" : $"/Shares/Edit?noteId={note.Id}&embed=1") : $"/Notes/View?id={note.Id}");
            ViewData["NoteId"] = note.Id;
            FolderId = null;
            return (true, share);
        }

        if (FolderId is { } folderId)
        {
            var (folder, level) = await access.FindFolderAsync(folderId, Access.Owner);
            if (folder is null || level != Access.Owner)
            {
                return (false, null);
            }

            ItemName = folder.Name;
            ItemKind = Text.T("Shares.Edit.FolderKind");
            ItemIcon = "folder";
            BackUrl = To($"/Notes?folder={folder.Id}");
            return (true, share);
        }

        return (false, null);
    }

    private async Task PrepareAsync()
    {
        var others = await db.Shares.AsNoTracking().Include(s => s.SharedWithUser)
            .Where(s => s.OwnerId == me.RequiredId && s.NoteId == NoteId && s.FolderId == FolderId && s.Id != Id)
            .OrderByDescending(s => s.CreateDate)
            .ToListAsync();
        Others = others.Select(s => new ShareListItem(s.Id, s.Kind, s.SharedWithUser?.Username, s.SharedWithUser?.DisplayName, s.Permission, s.ExpiresDate, s.PasswordHash != null,
            s.Label, s.Kind == ShareKind.Link ? shares.LinkUrl(RequestRoot, s) : null, s.ViewCount)).ToList();
        LinkCount = others.Count(s => s.Kind == ShareKind.Link) + (Kind == "Link" && !IsNew ? 1 : 0);
        ViewData["Title"] = IsNew ? Text.T("Common.Share") : Text.T("Shares.Edit.Title");
        ViewData["ActiveNav"] = "shares";
        Crumbs((Text.T("Shares.Title"), "/Shares/Mine"), (IsNew ? Text.T("Shares.Edit.ShareNamed", ItemName) : ItemName, null));
    }
}
