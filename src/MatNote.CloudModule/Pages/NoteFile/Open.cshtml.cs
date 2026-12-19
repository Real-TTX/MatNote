using MatCloud.Modules;
using MatNote.Data;
using MatNote.Hosting;
using MatNote.Localization;
using MatNote.Pages;
using MatNote.Services;
using MatNote.Services.Drive;
using Microsoft.AspNetCore.Mvc;

namespace MatNote.CloudModule.Pages.NoteFile;

/// <summary>
/// "Open in MatNote" at a file of the Drive (<see cref="NoteModule.FileHandlers"/>, docs/DRIVE.md step 5): MatCloud names the file with a token for this person. A file that
/// is one of their notes opens the note; any other one can be copied into the notes. The Drive checks on every call that the person may read it.
/// </summary>
[ServiceFilter(typeof(NoteCulture))]
[ServiceFilter(typeof(NotePersonFilter))]
public sealed class OpenModel(ICloudAccounts accounts, ICloudFiles files, DriveConnectionService connections, NoteService notes) : AppPageModel
{
    /// <summary>MatCloud's token of the file.</summary>
    [BindProperty(Name = "file", SupportsGet = true)] public string Token { get; set; } = string.Empty;

    public CloudFileInfo Info { get; private set; } = null!;

    /// <summary>The person has their notes on the Drive already.</summary>
    public bool IsConnected { get; private set; }

    public bool IsReadable { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (await FindAsync(ct) is not { } actor)
        {
            return NotFound();
        }

        if (long.TryParse(Info.Ref.Id, out var item) && await connections.NoteOfItemAsync(actor.UserId, item, ct) is { } note)
        {
            return LocalRedirect(To("/Notes/View?id=" + note));
        }

        return await ShowAsync(actor, ct);
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (await FindAsync(ct) is not { } actor)
        {
            return NotFound();
        }

        if (IsReadable && await files.OpenReadAsync(actor, Info.Ref, ct) is { } content)
        {
            await using (content)
            {
                using var memory = new MemoryStream();
                await content.CopyToAsync(memory, ct);
                if (await DriveSync.CopyAsync(notes, actor.UserId, Info.Name, memory.ToArray()) is { } note)
                {
                    Flash(Text.T("Connections.FromDrive.Copied"));
                    return LocalRedirect(To("/Notes/View?id=" + note.Id));
                }
            }
        }

        ModelState.AddModelError(string.Empty, Text.T("Connections.FromDrive.Unreadable"));
        IsReadable = false;
        return await ShowAsync(actor, ct);
    }

    private async Task<Actor?> FindAsync(CancellationToken ct)
    {
        if (accounts.Current is not { DeviceId: null } actor || files.Resolve(Token, actor, NoteModule.Id) is not { } file || await files.InfoAsync(actor, file, ct) is not { } info)
        {
            return null;
        }

        Info = info;
        IsReadable = DriveSync.TypeOf(info.Name) is not null && info.Size <= DriveSync.MaxTextBytes;
        return actor;
    }

    private async Task<IActionResult> ShowAsync(Actor actor, CancellationToken ct)
    {
        IsConnected = await connections.FindAsync(actor.UserId, ct) is { State: not DriveState.Setup };
        ViewData["Title"] = Info.Name;
        ViewData["PageSub"] = Info.Place;
        ViewData["Width"] = "narrow";
        Crumbs((Info.Name, null));
        return Page();
    }
}
