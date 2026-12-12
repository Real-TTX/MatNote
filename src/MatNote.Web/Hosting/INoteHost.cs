namespace MatNote.Hosting;

/// <summary>How a person reaches MatNote in a request: a page of a browser, or a device through an API for apps.</summary>
public enum NoteChannel
{
    Browser = 0,
    Device = 1,
}

/// <summary>
/// Who acts: MatNote's own picture of the person of a request, made by the host at its edge (the standalone MatNote from its session cookie, MatCloud's adapter
/// from MatCloud's actor). The business layer only ever sees this, never the host's user, actor or account (MatDesign docs/PRODUCT-MODULES.md section 1a).
/// </summary>
/// <param name="PersonId">The host's account id = the id of the <see cref="Data.Person"/>.</param>
/// <param name="SignInName">The name the person signs in with (what somebody types to share a note with them).</param>
/// <param name="DisplayName">The name of the person (a shared note shows it, nothing else).</param>
/// <param name="IsAdmin">An administrator of the host (manages accounts, never reads the notes of others).</param>
/// <param name="Channel">A browser or a device.</param>
/// <param name="DeviceName">The device's name for a device ("ANNA-PC"); null for a browser.</param>
public sealed record NoteActor(long PersonId, string SignInName, string DisplayName, bool IsAdmin, NoteChannel Channel = NoteChannel.Browser, string? DeviceName = null);

/// <summary>A person as the host knows it: for a share, the one person a sign-in name names.</summary>
/// <param name="Id">The host's account id.</param>
/// <param name="SignInName">The name the person signs in with.</param>
/// <param name="DisplayName">The name.</param>
public sealed record NotePerson(long Id, string SignInName, string DisplayName);

/// <summary>The limits of the installation that the host sets (the standalone MatNote: its System page).</summary>
/// <param name="MaxUploadMb">The largest file of a note or an attachment, in MB.</param>
/// <param name="TrashDays">How long a deleted note stays in the trash.</param>
public sealed record NoteLimits(int MaxUploadMb, int TrashDays);

/// <summary>
/// What MatNote's own full pages (the note pane of the list, a link share) take from the host: the person's look and the host's copy of MatUi (MatNote never
/// brings a toolkit of its own; the host's layout draws everything else).
/// </summary>
/// <param name="Theme">system, light or dark (<c>data-theme</c>).</param>
/// <param name="Scheme">The colour scheme (<c>data-scheme</c>): standard, paper, contrast or oled.</param>
/// <param name="ToolkitStylesheets">The addresses of MatUi's stylesheets, in their order (a copy's one <c>matui.css</c>, or the parts of the package).</param>
/// <param name="ToolkitBoot">The address of <c>matui.boot.js</c>.</param>
/// <param name="ToolkitScript">The address of <c>matui.js</c>.</param>
/// <param name="ToolkitSprite">MatUi's icon sprite, inline (MatNote adds its own, <see cref="NoteAssets.AppIcons"/>).</param>
/// <param name="Favicon">The address of the icon of the tab.</param>
public sealed record NoteLook(string Theme, string Scheme, IReadOnlyList<string> ToolkitStylesheets, string ToolkitBoot, string ToolkitScript, string ToolkitSprite, string Favicon);

/// <summary>
/// The seam between MatNote and the one who hosts it: the standalone MatNote (<c>src/MatNote</c>) and MatCloud (through <c>MatNote.CloudModule</c>) implement it
/// once, as a scoped service. MatNote.Web knows nothing of its host beyond these answers (MatDesign docs/PRODUCT-MODULES.md sections 1 and 1a, MatNote
/// docs/CLOUD-MODULE.md 1.6).
/// </summary>
public interface INoteHost
{
    /// <summary>Who acts in this request; null outside a request (background work) and for a visitor without an account (a link share).</summary>
    NoteActor? Actor { get; }

    /// <summary>The address MatNote's pages live under: <c>/</c> in the standalone MatNote, <c>/Note</c> in MatCloud (scripts read it from <c>data-matnote-base</c>).</summary>
    string BasePath { get; }

    /// <summary>The layout of the host that MatNote's pages are drawn in (its menu, its bar, its brand). It draws the partials <c>_NoteHead</c> and <c>_NoteShell</c>.</summary>
    string Layout { get; }

    /// <summary>The look of the person and the host's MatUi, for MatNote's own full pages (<c>_NoteLayoutEmbed</c>, <c>_NoteLayoutPublic</c>).</summary>
    NoteLook Look { get; }

    /// <summary>The connection to the host's PostgreSQL: MatNote's tables are there in the schema <c>matnote</c>.</summary>
    string ConnectionString { get; }

    /// <summary>The zone dates are shown in.</summary>
    TimeZoneInfo TimeZone { get; }

    /// <summary>The limits of the installation.</summary>
    NoteLimits Limits { get; }

    /// <summary>The address the host is reached at from outside (for the address of a link share); null = the address of the request.</summary>
    string? PublicUrl { get; }

    /// <summary>
    /// The one person a share names, by exactly what was typed (never a list of all accounts): the standalone MatNote by the exact user name of an active
    /// account, MatCloud by the exact sign-in name. Null when there is no such account.
    /// </summary>
    Task<NotePerson?> FindPersonAsync(string signInName, CancellationToken ct = default);
}
