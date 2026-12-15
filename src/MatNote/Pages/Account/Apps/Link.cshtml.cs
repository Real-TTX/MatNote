using MatNote.Services;
using MatNote.Services.Devices;
using Microsoft.AspNetCore.Mvc;

namespace MatNote.Pages.Account.Apps;

/// <summary>
/// The page of the sign-in of a device (the <c>verificationUrl</c> of <c>device/start</c>): behind MatNote's sign-in (with two-step verification; the sign-in comes back
/// here with the code), it shows the app, the name of the device and the code the app shows, and the person allows or denies the device for their own account – any
/// person, not only administrators. Without a code (or with an old one) the person types the code.
/// </summary>
public sealed class LinkModel(AppDeviceService devices, CurrentUser current) : AppPageModel
{
    [BindProperty(SupportsGet = true)]
    public string Code { get; set; } = string.Empty;

    public DeviceRequest? Device { get; private set; }

    public string AccountName => current.Snapshot is { } s ? $"{s.DisplayName}, {s.Username}" : string.Empty;

    public async Task OnGetAsync()
    {
        Device = await devices.FindAsync(Code, HttpContext.RequestAborted);
        if (Device is null && !string.IsNullOrWhiteSpace(Code))
        {
            ModelState.AddModelError(nameof(Code), "This code is not known or expired. Start the sign-in in the app again.");
        }
    }

    public Task<IActionResult> OnPostAllowAsync() => DecideAsync(true);

    public Task<IActionResult> OnPostDenyAsync() => DecideAsync(false);

    private async Task<IActionResult> DecideAsync(bool allow)
    {
        var request = await devices.DecideAsync(current.RequiredId, Code, allow, HttpContext.RequestAborted);
        if (request is null)
        {
            ModelState.AddModelError(nameof(Code), "This code is not known or expired. Start the sign-in in the app again.");
            return Page();
        }

        Flash(allow ? $"“{request.DeviceName}” is connected. The app goes on by itself." : $"“{request.DeviceName}” was denied.");
        return RedirectToPage("Index");
    }
}
