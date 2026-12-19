using MatNote.Data;
using MatNote.Hosting;
using MatNote.Localization;
using MatNote.Services;
using MatNote.Services.Drive;
using Microsoft.AspNetCore.Mvc;

namespace MatNote.Pages.Connections;

/// <summary>
/// The connection of the signed-in person with a Drive (docs/DRIVE.md section 6): connect (a sign-in in the browser with a code), choose the notes and the folder, see how
/// it stands, pause, disconnect. Only where the host switched it on (<see cref="NoteAddresses.DriveConnections"/>); elsewhere the page does not exist.
/// </summary>
public sealed class IndexModel(CurrentPerson me, NoteAddresses addresses, INoteHost host, DriveConnectionService connections, DriveSignIns signIns, FolderService folders,
    MarkdownConversionService conversion, DriveWake sync) : AppPageModel
{
    /// <summary>The names of notes shown when MatNote cannot read their file.</summary>
    public const int MaxNames = 10;

    [BindProperty] public string Server { get; set; } = "https://matcloud.info";

    /// <summary>The folder of MatNote to connect (its id); empty for all notes.</summary>
    [BindProperty] public string NoteFolder { get; set; } = string.Empty;

    [BindProperty] public string DrivePath { get; set; } = string.Empty;

    [BindProperty] public bool Convert { get; set; } = true;

    [BindProperty] public bool RemoveFiles { get; set; }

    public DriveConnection? Connection { get; private set; }

    /// <summary>The Drive is the one of the host: no address, no sign-in.</summary>
    public bool IsHostDrive => addresses.HostDrive;

    public DriveSignIn? Running { get; private set; }

    public DrivePreview Preview { get; private set; } = new(0, 0, 0);

    public int Files { get; private set; }

    public int Changed { get; private set; }

    public List<(long Id, string Title)> ChangedNotes { get; private set; } = [];

    public List<Choice> FolderChoices { get; private set; } = [];

    /// <summary>The name of the connected folder of MatNote; null for all notes.</summary>
    public string? NoteFolderName { get; private set; }

    /// <summary>What the script compares: another value, and the page is loaded again. Empty when there is nothing to wait for.</summary>
    public string Watch { get; private set; } = string.Empty;

    public string KindName => (Running?.Kind ?? Connection?.Kind) == DriveKind.MatDrive ? "MatDrive" : "MatCloud";

    public override void OnPageHandlerExecuting(Microsoft.AspNetCore.Mvc.Filters.PageHandlerExecutingContext context)
    {
        if (!addresses.DriveConnections)
        {
            context.Result = NotFound();
        }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        DrivePath = addresses.DriveFolder;
        await PrepareAsync();
        return Page();
    }

    /// <summary>Asked by the page every few seconds while something is going on: a running sign-in is asked about at the Drive, and the answer changes when the page has something new to show.</summary>
    public async Task<IActionResult> OnGetStateAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (signIns.Current(me.RequiredId) is not null)
        {
            var (state, result) = await signIns.PollAsync(me.RequiredId, ct);
            switch (state)
            {
                case DriveSignInState.Done:
                    await connections.SignedInAsync(me.RequiredId, result!, ct);
                    break;
                case DriveSignInState.Refused:
                    FlashError(Text.T("Connections.SignIn.Refused"));
                    break;
                case DriveSignInState.Expired:
                    FlashError(Text.T("Connections.SignIn.Expired"));
                    break;
            }
        }

        return new JsonResult(new { state = WatchOf(await connections.FindAsync(me.RequiredId, ct), signIns.Current(me.RequiredId)) });
    }

    /// <summary>The page of the Drive with the file of a note ("Open on the Drive" at the note).</summary>
    public async Task<IActionResult> OnGetFileAsync(long id)
    {
        try
        {
            if (await connections.PageOfAsync(me.RequiredId, id, HttpContext.RequestAborted) is { } page)
            {
                return Redirect(page);
            }
        }
        catch (DriveException)
        {
            // said below
        }

        FlashError(Text.T("Connections.File.Gone"));
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostConnectAsync()
    {
        if (IsHostDrive)
        {
            return RedirectToPage();
        }

        try
        {
            await signIns.StartAsync(me.RequiredId, Server, DeviceName(), HttpContext.RequestAborted);
            return RedirectToPage();
        }
        catch (DriveSignInException ex)
        {
            ModelState.AddModelError(nameof(Server), ex.Problem switch
            {
                DriveSignInProblem.BadAddress => Text.T("Connections.Server.Bad"),
                DriveSignInProblem.NotADrive => Text.T("Connections.Server.NotADrive"),
                _ => Text.T("Connections.Server.Unreachable"),
            });
            await PrepareAsync();
            return Page();
        }
    }

    public IActionResult OnPostCancel()
    {
        signIns.Cancel(me.RequiredId);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSetupAsync()
    {
        var ct = HttpContext.RequestAborted;
        var connection = IsHostDrive ? await connections.HostAsync(me.RequiredId, ct) : await connections.FindAsync(me.RequiredId, ct);
        if (connection is not { State: DriveState.Setup })
        {
            return RedirectToPage();
        }

        long? folder = null;
        if (NoteFolder.Length > 0)
        {
            if (long.TryParse(NoteFolder, out var parsed) && (await folders.RefsAsync(me.RequiredId)).Any(r => r.Id == parsed))
            {
                folder = parsed;
            }
            else
            {
                ModelState.AddModelError(nameof(NoteFolder), Text.T("Folders.ChooseOwn"));
            }
        }

        var path = DriveConnectionService.PathParts(DrivePath);
        if (path is null)
        {
            ModelState.AddModelError(nameof(DrivePath), Text.T("Connections.Path.Bad"));
        }

        if (ModelState.IsValid)
        {
            try
            {
                var root = (string.IsNullOrWhiteSpace(host.PublicUrl) ? RequestRoot : host.PublicUrl).TrimEnd('/') + host.BasePath.TrimEnd('/');
                await connections.SetUpAsync(connection, folder, path!, root + "/Notes/View?id=", async () =>
                {
                    if (Convert && (folder is { } id ? await conversion.ConvertFolderAsync(id) : await conversion.ConvertAllAsync()) is { Converted: > 0 } result)
                    {
                        Flash(Text.T("Connections.Setup.Converted", result.Converted));
                    }
                }, ct);
                return RedirectToPage();
            }
            catch (DriveException ex)
            {
                ModelState.AddModelError(nameof(DrivePath), ex.Failure switch
                {
                    DriveFailure.NameTaken => Text.T("Connections.Path.IsFile"),
                    DriveFailure.SignedOut => Text.T("Connections.Problem.SignedOut"),
                    DriveFailure.Full => Text.T("Connections.Problem.Full"),
                    DriveFailure.Refused => Text.T("Connections.Problem.Refused"),
                    _ => Text.T("Connections.Problem.Unreachable"),
                });
            }
        }

        await PrepareAsync();
        return Page();
    }

    public Task<IActionResult> OnPostSyncAsync() => DoAsync(connections.RequestAsync);

    public Task<IActionResult> OnPostPauseAsync() => DoAsync(connections.PauseAsync);

    public Task<IActionResult> OnPostResumeAsync() => DoAsync(connections.ResumeAsync);

    public Task<IActionResult> OnPostAllowRemovalsAsync() => DoAsync(connections.AllowRemovalsAsync);

    public Task<IActionResult> OnPostAllowNoteRemovalsAsync() => DoAsync(connections.AllowNoteRemovalsAsync);

    public Task<IActionResult> OnPostRemakeFilesAsync() => DoAsync(connections.RemakeFilesAsync);

    public Task<IActionResult> OnPostAllowArrivalsAsync() => DoAsync(connections.AllowArrivalsAsync);

    public Task<IActionResult> OnPostOverwriteAsync() => DoAsync(connections.OverwriteAsync);

    public Task<IActionResult> OnPostChooseAgainAsync() => DoAsync(connections.ChooseAgainAsync);

    public async Task<IActionResult> OnPostDisconnectAsync()
    {
        await connections.DisconnectAsync(me.RequiredId, RemoveFiles, HttpContext.RequestAborted);
        Flash(Text.T(RemoveFiles ? "Connections.Disconnect.Leaving" : "Connections.Disconnect.Done"));
        return RedirectToPage();
    }

    private async Task<IActionResult> DoAsync(Func<long, CancellationToken, Task> action)
    {
        await action(me.RequiredId, HttpContext.RequestAborted);
        return RedirectToPage();
    }

    private async Task PrepareAsync()
    {
        var ct = HttpContext.RequestAborted;
        ViewData["Title"] = Text.T("Connections.Title");
        Crumbs((Text.T("Connections.Title"), null));
        Connection = await connections.FindAsync(me.RequiredId, ct) ?? (IsHostDrive ? new DriveConnection { Kind = DriveKind.Host, State = DriveState.Setup } : null);
        Running = signIns.Current(me.RequiredId);
        Watch = WatchOf(Connection, Running);
        if (Connection is null)
        {
            return;
        }

        Preview = await connections.PreviewAsync(me.RequiredId, ct);
        FolderChoices = Connection.State == DriveState.Setup ? await folders.ChoicesAsync(me.RequiredId) : [];
        NoteFolderName = Connection.FolderId is { } folder ? (await folders.ChoicesAsync(me.RequiredId)).FirstOrDefault(f => f.Value == folder.ToString(System.Globalization.CultureInfo.InvariantCulture))?.Label : null;
        (Files, Changed) = await connections.FilesAsync(Connection, ct);
        ChangedNotes = Changed > 0 ? await connections.ChangedAsync(Connection, MaxNames, ct) : [];
    }

    /// <summary>Something is going on while a sign-in waits, a run is asked for or the files go; a page that shows a problem or a quiet connection asks nothing.</summary>
    private string WatchOf(DriveConnection? connection, DriveSignIn? signIn)
        => signIn is not null ? "signin"
            : connection is null ? "none"
            : connection.State is DriveState.Active or DriveState.Leaving
                ? $"{connection.State}-{connection.Problem}-{IsSyncing(connection)}-{connection.LastSyncDate?.Ticks ?? 0}"
                : connection.State.ToString();

    /// <summary>A sync was asked for or runs in this moment.</summary>
    public bool IsSyncing(DriveConnection connection) => connection.State == DriveState.Active && (connection.IsRequested || sync.IsRunning(connection.Id));

    /// <summary>Whether the page has to ask for news at all.</summary>
    public bool IsWaiting => Running is not null || Connection is { State: DriveState.Leaving } or { State: DriveState.Active, Problem: DriveProblem.None };

    /// <summary>How this MatNote is called in the list of devices of the Drive.</summary>
    private string DeviceName()
    {
        var address = Uri.TryCreate(host.PublicUrl, UriKind.Absolute, out var uri) ? uri.Host : Request.Host.Host;
        var name = $"MatNote ({address})";
        return name.Length > 60 ? name[..60] : name;
    }
}
