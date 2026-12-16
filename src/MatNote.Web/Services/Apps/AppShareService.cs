using MatNote.Data;
using MatNote.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services.Apps;

/// <summary>
/// A share of the person's own note or folder as the API for apps gives it (docs/APP-API.md): <see cref="Kind"/> <c>person</c> (with <see cref="UserName"/> as the
/// owner typed it and the display name) or <c>link</c> (with its address, label, password yes/no, downloads, views). <see cref="Until"/> is the last day it works.
/// <see cref="Title"/> (the note's title or the folder's name) only in the list of all the person's shares (<c>GET shares</c>).
/// </summary>
public sealed record AppShare(
    long Id, string Kind, long? NoteId, long? FolderId, string? UserName, string? Name, string Permission, string? Until, bool HasPassword, bool AllowDownload,
    string? Label, string? Url, int Views, string? Title = null);

/// <summary>
/// What an app sends to share or to change a share. To make one: <see cref="NoteId"/> or <see cref="FolderId"/>, <see cref="Kind"/> (<c>person</c> needs
/// <see cref="UserName"/>). To change one: only the fields that change (<see cref="Until"/> empty = no end).
/// </summary>
public sealed record AppShareInput(
    long? NoteId, long? FolderId, string? Kind, string? UserName, string? Permission, string? Until, string? Password, bool? RemovePassword, bool? AllowDownload, string? Label);

/// <summary>A folder somebody shared with the person (its subfolders come too, with <see cref="ParentId"/> inside the shared tree).</summary>
public sealed record AppSharedFolder(long Id, long? ParentId, string Name, string Owner, string Permission);

/// <summary>A note somebody shared with the person, alone or in a shared folder (<see cref="FolderId"/>): who (the display name, nothing else) and what they may do.</summary>
public sealed record AppSharedItem(long Id, long? FolderId, string Title, string Type, string Owner, string Permission, string Revision);

/// <summary>What others share with the person: the shared folders as a tree and the notes in them or shared alone.</summary>
public sealed record AppShared(IReadOnlyList<AppSharedFolder> Folders, IReadOnlyList<AppSharedItem> Notes);

/// <summary>
/// Sharing from an app (docs/CLOUD-MODULE.md 6.3): the shares of the person's own note or folder, making, changing and stopping them, and what others share with the
/// person. Every rule is <see cref="ShareService"/>'s (the same as the page Shares/Edit): only the owner shares, a person is named by the exact sign-in name and never
/// listed, an unknown name and a name that cannot be shared with give the same answer. A share that is not the person's answers 404, as one that does not exist.
/// </summary>
public sealed class AppShareService(NoteDb db, CurrentPerson me, AccessService access, ShareService shares)
{
    /// <summary>The shares of the person's own note (or folder); 404 when it is not theirs.</summary>
    public async Task<AppResult<IReadOnlyList<AppShare>>> ListAsync(long? noteId, long? folderId, string requestRoot, CancellationToken ct = default)
    {
        if (!await shares.OwnsAsync(noteId, folderId))
        {
            return AppResult<IReadOnlyList<AppShare>>.NotFound();
        }

        var id = me.RequiredId;
        var rows = await db.Shares.AsNoTracking().Include(s => s.SharedWithUser)
            .Where(s => s.OwnerId == id && (noteId != null ? s.NoteId == noteId : s.FolderId == folderId))
            .OrderByDescending(s => s.CreateDate).ToListAsync(ct);
        return AppResult<IReadOnlyList<AppShare>>.Ok(rows.Select(s => Map(s, requestRoot)).ToList());
    }

    /// <summary>
    /// Every share of the person's own notes and folders ("Von mir geteilt" of an app), newest first, with the title of what is shared; a share of a note or folder
    /// in the trash is left out (it works again when the note comes back).
    /// </summary>
    public async Task<IReadOnlyList<AppShare>> MineAsync(string requestRoot, CancellationToken ct = default)
    {
        var id = me.RequiredId;
        var rows = await db.Shares.AsNoTracking().Include(s => s.SharedWithUser)
            .Where(s => s.OwnerId == id
                && ((s.NoteId != null && db.Notes.Any(n => n.Id == s.NoteId)) || (s.FolderId != null && db.Folders.Any(f => f.Id == s.FolderId))))
            .OrderByDescending(s => s.CreateDate)
            .Select(s => new { Share = s, Title = s.NoteId != null ? db.Notes.Where(n => n.Id == s.NoteId).Select(n => n.Title).FirstOrDefault() : db.Folders.Where(f => f.Id == s.FolderId).Select(f => f.Name).FirstOrDefault() })
            .ToListAsync(ct);
        return rows.Select(row => Map(row.Share, requestRoot) with { Title = row.Title }).ToList();
    }

    public async Task<AppResult<AppShare>> CreateAsync(AppShareInput input, string requestRoot, CancellationToken ct = default)
    {
        var noteId = input.NoteId;
        var folderId = noteId is null ? input.FolderId : null;
        if (noteId is null && folderId is null)
        {
            return AppResult<AppShare>.Invalid("noteId", Text.T("Api.ShareTarget"));
        }

        if (!await shares.OwnsAsync(noteId, folderId))
        {
            return AppResult<AppShare>.NotFound();
        }

        ShareKind kind;
        switch ((input.Kind ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "person":
                kind = ShareKind.User;
                break;
            case "link":
                kind = ShareKind.Link;
                break;
            default:
                return AppResult<AppShare>.Invalid("kind", Text.T("Api.ShareKind"));
        }

        var request = new ShareRequest(kind, input.UserName, IsEdit(input.Permission), input.Until, input.Password, false, input.AllowDownload ?? true, input.Label);
        return await SaveAsync(null, noteId, folderId, request, requestRoot, 201, ct);
    }

    public async Task<AppResult<AppShare>> UpdateAsync(long id, AppShareInput input, string requestRoot, CancellationToken ct = default)
    {
        var share = await shares.FindOwnAsync(me.RequiredId, id, ct);
        if (share is null || !await shares.OwnsAsync(share.NoteId, share.FolderId))
        {
            return AppResult<AppShare>.NotFound();
        }

        // what the app leaves out stays as it is
        var request = new ShareRequest(
            share.Kind,
            null,
            input.Permission is null ? share.Permission == SharePermission.Edit : IsEdit(input.Permission),
            input.Until ?? shares.UntilOf(share),
            input.Password,
            input.RemovePassword ?? false,
            input.AllowDownload ?? share.AllowExport,
            input.Label ?? share.Label);
        return await SaveAsync(share, share.NoteId, share.FolderId, request, requestRoot, 200, ct);
    }

    public async Task<AppResult<long>> DeleteAsync(long id, CancellationToken ct = default)
        => await shares.StopAsync(me.RequiredId, id, ct) is { } share ? AppResult<long>.Ok(share.Id, 204) : AppResult<long>.NotFound();

    /// <summary>What others share with the person now: their folders as trees (a subfolder names its parent inside what is shared) and the notes, alone or in them.</summary>
    public async Task<AppShared> SharedAsync(CancellationToken ct = default)
    {
        var id = me.RequiredId;
        var scope = await access.ScopeAsync();
        var folderIds = scope.Folders.Keys.ToList();
        var folders = folderIds.Count == 0
            ? []
            : await db.Folders.AsNoTracking().Include(f => f.Owner).Where(f => folderIds.Contains(f.Id) && f.OwnerId != id).OrderBy(f => f.Name).ToListAsync(ct);
        var inScope = folders.Select(f => f.Id).ToHashSet();
        var visible = await access.VisibleNotesAsync();
        var notes = await visible.AsNoTracking().Where(n => n.OwnerId != id).Include(n => n.Owner).OrderBy(n => n.Title).ToListAsync(ct);
        return new AppShared(
            folders.Select(f => new AppSharedFolder(f.Id, f.ParentId is { } p && inScope.Contains(p) ? p : null, f.Name, f.Owner?.DisplayName ?? string.Empty,
                scope.For(f) == Access.Edit ? "edit" : "read")).ToList(),
            notes.Select(n => new AppSharedItem(n.Id, n.FolderId is { } f && inScope.Contains(f) ? f : null, n.Title, NoteAppService.TypeName(n.Type),
                n.Owner?.DisplayName ?? string.Empty, scope.For(n) == Access.Edit ? "edit" : "read", NoteAppService.RevisionOf(n.UpdateDate))).ToList());
    }

    private async Task<AppResult<AppShare>> SaveAsync(Share? share, long? noteId, long? folderId, ShareRequest request, string requestRoot, int status, CancellationToken ct)
    {
        var outcome = await shares.SaveAsync(me.RequiredId, share, noteId, folderId, request, ct);
        if (!outcome.Ok)
        {
            var (field, message) = outcome.Errors[0];
            return AppResult<AppShare>.Invalid(char.ToLowerInvariant(field[0]) + field[1..], message);
        }

        var saved = await db.Shares.AsNoTracking().Include(s => s.SharedWithUser).FirstAsync(s => s.Id == outcome.Share!.Id, ct);
        return AppResult<AppShare>.Ok(Map(saved, requestRoot), status);
    }

    private static bool IsEdit(string? permission) => string.Equals(permission?.Trim(), "edit", StringComparison.OrdinalIgnoreCase);

    private AppShare Map(Share s, string requestRoot) => new(
        s.Id,
        s.Kind == ShareKind.User ? "person" : "link",
        s.NoteId,
        s.FolderId,
        s.SharedWithUser?.Username,
        s.SharedWithUser?.DisplayName,
        s.Permission == SharePermission.Edit ? "edit" : "read",
        shares.UntilOf(s),
        s.PasswordHash is not null,
        s.Kind == ShareKind.Link && s.AllowExport,
        s.Label,
        s.Kind == ShareKind.Link ? shares.LinkUrl(requestRoot, s) : null,
        s.ViewCount);
}
