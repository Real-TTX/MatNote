using MatNote.Services;
using MatNote.Services.Devices;
using Microsoft.AspNetCore.Mvc;

namespace MatNote.Pages.Account.Apps;

/// <summary>
/// Account › Connected apps: the devices that signed in to the API for apps (MatNote for the desktop) with the app, the device, when it was connected and last used;
/// "Disconnect" ends its token at once (the app answers 401 and signs the library out).
/// </summary>
public sealed class IndexModel(AppDeviceService devices, CurrentUser current) : AppPageModel
{
    public List<ConnectedApp> Devices { get; private set; } = [];

    public async Task OnGetAsync() => Devices = await devices.ListAsync(current.RequiredId, HttpContext.RequestAborted);

    public async Task<IActionResult> OnPostDisconnectAsync(long id)
    {
        if (await devices.RevokeAsync(current.RequiredId, id, HttpContext.RequestAborted) is { } name)
        {
            Flash($"“{name}” is disconnected.");
        }

        return RedirectToPage();
    }
}
