namespace MatNote.Hosting;

/// <summary>
/// Where the host maps MatNote's endpoints (the defaults are the standalone MatNote's). The pages' scripts read the live address from the shell
/// (<c>#mn-shell[data-matnote-live]</c>); the API for apps is documented at its address (docs/APP-API.md).
/// </summary>
public sealed class NoteAddresses
{
    /// <summary>What the pages ask with the browser's cookie (the live list): <c>/api/note</c>; MatCloud: <c>/live/note</c>.</summary>
    public string BrowserApi { get; set; } = "/api/note";

    /// <summary>The API for apps (ThixNote, docs/APP-API.md): <c>/api/apps/v1</c>; MatCloud: <c>/api/v1/note</c>.</summary>
    public string AppApi { get; set; } = "/api/apps/v1";

    /// <summary>What kind of server an app is connected to (<c>GET me</c> → <c>server.kind</c>): <c>matnote</c>, MatCloud's adapter says <c>matcloud</c>.</summary>
    public string ServerKind { get; set; } = "matnote";

    /// <summary>
    /// A person can connect a Drive (a MatCloud or a MatDrive) and have their notes there as files (docs/DRIVE.md, the page <c>/Connections</c>). Off by default: the
    /// standalone MatNote switches it on; inside MatCloud the Drive is the neighbour and needs no connection (a later step).
    /// </summary>
    public bool DriveConnections { get; set; }

    /// <summary>The partial of the host with the tabs of the account, drawn above <c>/Connections</c>; null for none.</summary>
    public string? AccountTabs { get; set; }

    /// <summary>The version of the host, as a Drive shows it with the device.</summary>
    public string AppVersion { get; set; } = "0.0.0";
}
