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
}
