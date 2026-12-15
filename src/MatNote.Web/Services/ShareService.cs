using System.Collections.Concurrent;
using MatNote.Data;
using MatNote.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services;

/// <summary>
/// What a person asks for when they share or change a share (the page Shares/Edit and the API for apps say the same with it). <see cref="Until"/> is the last day
/// the share works in the host's zone (<c>yyyy-MM-dd</c>), empty for no end; <see cref="UserName"/> only for a new share with a person; password, downloads and
/// label only for a link.
/// </summary>
public sealed record ShareRequest(ShareKind Kind, string? UserName, bool Edit, string? Until, string? Password, bool RemovePassword, bool AllowExport, string? Label);

/// <summary>What became of a <see cref="ShareRequest"/>: the share, or why not (field names as the page has them: <c>UserName</c>, <c>Until</c>, <c>Password</c>).</summary>
public sealed record ShareOutcome(Share? Share, NotePerson? Person, IReadOnlyList<(string Field, string Message)> Errors)
{
    public bool Ok => Errors.Count == 0 && Share is not null;
}

/// <summary>
/// Shares: making, changing and stopping them (one set of rules for the pages and the API for apps), the address of a link, finding a valid link, the password of
/// a link, and the limit on guessing user names. Only the owner of a note or folder shares it; a person is named by the exact sign-in name, never chosen from a list.
/// </summary>
public sealed class ShareService(NoteDb db, PasswordService passwords, INoteHost host, AccessService access, PeopleService people, Clock clock)
{
    public const string FieldUserName = "UserName";
    public const string FieldUntil = "Until";
    public const string FieldPassword = "Password";

    /// <summary>Whether the signed-in person owns the note (or else the folder) a share is about.</summary>
    public async Task<bool> OwnsAsync(long? noteId, long? folderId)
    {
        if (noteId is { } n)
        {
            var (note, level) = await access.FindNoteAsync(n, Access.Owner);
            return note is not null && level == Access.Owner;
        }

        if (folderId is { } f)
        {
            var (folder, level) = await access.FindFolderAsync(f, Access.Owner);
            return folder is not null && level == Access.Owner;
        }

        return false;
    }

    /// <summary>A share of the person (tracked, to change it), or null.</summary>
    public Task<Share?> FindOwnAsync(long ownerId, long id, CancellationToken ct = default)
        => db.Shares.FirstOrDefaultAsync(s => s.Id == id && s.OwnerId == ownerId, ct);

    /// <summary>The last day a share works, in the host's zone (<c>yyyy-MM-dd</c>), or null for no end.</summary>
    public string? UntilOf(Share share)
        => share.ExpiresDate is { } end ? clock.ToLocal(end.AddSeconds(-1)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>
    /// Makes a share of the note or folder (<paramref name="share"/> null) or changes <paramref name="share"/> (its kind and person stay). The caller has checked that
    /// the person owns what is shared (<see cref="OwnsAsync"/>). The same note or folder for the same person is one share: it is changed, not doubled.
    /// </summary>
    public async Task<ShareOutcome> SaveAsync(long ownerId, Share? share, long? noteId, long? folderId, ShareRequest request, CancellationToken ct = default)
    {
        var errors = new List<(string, string)>();
        var kind = share?.Kind ?? request.Kind;
        NotePerson? target = null;
        if (kind == ShareKind.User && share is null)
        {
            var name = (request.UserName ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                errors.Add((FieldUserName, Text.T("Shares.Edit.UserNameRequired")));
            }
            else if (!AllowLookup(ownerId))
            {
                errors.Add((FieldUserName, Text.T("Shares.Edit.TooManyTries")));
            }
            else
            {
                // the host names the one person (never a list): the standalone MatNote by the exact user name of an active account
                target = await host.FindPersonAsync(name, ct);
                if (target is null)
                {
                    errors.Add((FieldUserName, Text.T("Shares.Edit.NoSuchUser")));
                }
                else if (target.Id == ownerId)
                {
                    errors.Add((FieldUserName, Text.T("Shares.Edit.ThatIsYou")));
                }
            }
        }

        DateTime? expires = null;
        var until = (request.Until ?? string.Empty).Trim();
        if (until.Length > 0)
        {
            if (!DateTime.TryParseExact(until, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
            {
                errors.Add((FieldUntil, Text.T("Shares.Edit.ChooseDate")));
            }
            else if (day.Date < clock.ToLocal(DateTime.UtcNow).Date)
            {
                errors.Add((FieldUntil, Text.T("Shares.Edit.DayInPast")));
            }
            else
            {
                expires = clock.ToUtc(day.Date.AddDays(1));
            }
        }

        var password = request.Password ?? string.Empty;
        if (kind == ShareKind.Link && password.Length > 0 && password.Length < 4)
        {
            errors.Add((FieldPassword, Text.T("Shares.Edit.PasswordShort")));
        }

        if (errors.Count > 0)
        {
            return new ShareOutcome(null, target, errors);
        }

        if (target is not null)
        {
            // the person a share names gets a row in matnote."Person" (the share points to it)
            await people.EnsureAsync(target, ct);
        }

        if (share is null)
        {
            share = kind == ShareKind.User
                ? await db.Shares.FirstOrDefaultAsync(s => s.Kind == ShareKind.User && s.SharedWithUserId == target!.Id && s.NoteId == noteId && s.FolderId == folderId, ct)
                : null;
            if (share is null)
            {
                share = new Share { Kind = kind, OwnerId = ownerId, NoteId = noteId, FolderId = noteId is null ? folderId : null, SharedWithUserId = target?.Id };
                db.Shares.Add(share);
            }
        }

        share.Permission = kind == ShareKind.User && request.Edit ? SharePermission.Edit : SharePermission.Read;
        share.ExpiresDate = expires;
        share.Label = string.IsNullOrWhiteSpace(request.Label) ? null : request.Label.Trim();
        if (kind == ShareKind.Link)
        {
            share.AllowExport = request.AllowExport;
            if (request.RemovePassword)
            {
                share.PasswordHash = null;
            }

            if (password.Length > 0)
            {
                share.PasswordHash = HashPassword(password);
            }
        }

        await db.SaveChangesAsync(ct);
        return new ShareOutcome(share, target, []);
    }

    /// <summary>Stops a share of the person; null when it is not theirs.</summary>
    public async Task<Share?> StopAsync(long ownerId, long id, CancellationToken ct = default)
    {
        var share = await FindOwnAsync(ownerId, id, ct);
        if (share is null)
        {
            return null;
        }

        db.Shares.Remove(share);
        await db.SaveChangesAsync(ct);
        return share;
    }

    public const string UnlockCookiePrefix = "matnote.share.";

    // How often one person may try a user name in the share form: a name is the only thing that tells a user from a stranger, so guessing them is slowed down.
    private static readonly ConcurrentDictionary<long, (int Count, DateTime Since)> Lookups = new();
    private const int MaxLookups = 20;
    private static readonly TimeSpan LookupWindow = TimeSpan.FromMinutes(10);

    /// <summary>The address of a link share, built on the public address of the host (the standalone MatNote: its System page) or the address of the request (<paramref name="requestRoot"/>: scheme, host and path base), and its base path.</summary>
    public string LinkUrl(string requestRoot, Share share)
    {
        var configured = (host.PublicUrl ?? string.Empty).Trim().TrimEnd('/');
        var root = configured.Length > 0 ? configured : requestRoot;
        return $"{root}{host.BasePath.TrimEnd('/')}/s/{share.Token:N}";
    }

    public static bool IsExpired(Share share) => share.ExpiresDate is { } end && end <= DateTime.UtcNow;

    /// <summary>The link share with this token while it is valid: not ended, not expired, and the note or folder it points to still exists.</summary>
    public async Task<Share?> FindLinkAsync(string token)
    {
        if (!Guid.TryParse(token, out var guid))
        {
            return null;
        }

        var share = await db.Shares.AsNoTracking().FirstOrDefaultAsync(s => s.Token == guid && s.Kind == ShareKind.Link);
        if (share is null || IsExpired(share))
        {
            return null;
        }

        var exists = share.NoteId is { } noteId
            ? await db.Notes.AnyAsync(n => n.Id == noteId)
            : share.FolderId is { } folderId && await db.Folders.AnyAsync(f => f.Id == folderId);
        return exists ? share : null;
    }

    public bool CheckPassword(Share share, string? password) => share.PasswordHash is null || passwords.Verify(share.PasswordHash, password ?? string.Empty);

    public string HashPassword(string password) => passwords.Hash(password);

    /// <summary>Counts a try of a user name for this person; <c>false</c> when they have tried too often.</summary>
    public static bool AllowLookup(long userId)
    {
        var now = DateTime.UtcNow;
        var entry = Lookups.AddOrUpdate(userId, _ => (1, now), (_, old) => now - old.Since > LookupWindow ? (1, now) : (old.Count + 1, old.Since));
        return entry.Count <= MaxLookups;
    }

    /// <summary>The name of what is shared, with its kind: for the lists.</summary>
    public static string TargetName(Share share) => share.Note?.Title ?? share.Folder?.Name ?? Text.T("Messages.Share.Deleted");
}
