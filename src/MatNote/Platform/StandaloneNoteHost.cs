using MatNote.Data;
using MatNote.Hosting;
using MatNote.Services;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Platform;

/// <summary>
/// The standalone MatNote as MatNote's host (<see cref="INoteHost"/>, MatDesign docs/PRODUCT-MODULES.md section 1, MatNote docs/CLOUD-MODULE.md 1.6): the person of
/// a request comes from the session cookie (<see cref="CurrentUser"/>), a share names a person by the exact user name of an active account, the limits, the zone and
/// the public address are those of the System page, the pages are drawn in the shell's <c>_Layout</c> at <c>/</c>.
/// </summary>
public sealed class StandaloneNoteHost(CurrentUser current, DatabaseInfo database, ConfigStore<AppConfig> config, ShellClock clock, Assets assets, AppDbContext accounts) : INoteHost
{
    public NoteActor? Actor => current.Snapshot is { } user
        ? current.Device is { } device
            ? new NoteActor(user.Id, user.Username, user.DisplayName, user.Role == UserRole.Admin, NoteChannel.Device, device.Name)
            : new NoteActor(user.Id, user.Username, user.DisplayName, user.Role == UserRole.Admin)
        : null;

    public string BasePath => "/";

    public string Layout => "_Layout";

    public NoteLook Look => new(
        current.Snapshot?.Theme ?? "system",
        current.Snapshot?.Scheme ?? "standard",
        [.. UiAssets.Stylesheets.Select(s => s + "?v=" + assets.Hash)],
        UiAssets.BootScript + "?v=" + assets.Hash,
        UiAssets.Script + "?v=" + assets.Hash,
        assets.ToolkitSprite,
        "/favicon.svg");

    public string ConnectionString => database.ConnectionString;

    public TimeZoneInfo TimeZone => clock.Zone;

    public NoteLimits Limits => new(config.Value.MaxUploadMb, config.Value.TrashDays);

    public string? PublicUrl => string.IsNullOrWhiteSpace(config.Value.PublicBaseUrl) ? null : config.Value.PublicBaseUrl;

    public async Task<NotePerson?> FindPersonAsync(string signInName, CancellationToken ct = default)
    {
        var name = LoginService.Normalize(signInName);
        return await accounts.Users.AsNoTracking()
            .Where(u => u.Username == name && u.IsActive)
            .Select(u => new NotePerson(u.Id, u.Username, u.DisplayName))
            .FirstOrDefaultAsync(ct);
    }
}
