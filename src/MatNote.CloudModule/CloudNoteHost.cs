using MatCloud.Modules;
using MatNote.Hosting;
using MatUi.Razor;
using Microsoft.Extensions.Configuration;

namespace MatNote.CloudModule;

/// <summary>
/// MatCloud as MatNote's host (<see cref="INoteHost"/>): the translation at the edge (MatDesign docs/PRODUCT-MODULES.md section 1a). MatCloud's <see cref="Actor"/>
/// becomes MatNote's <see cref="NoteActor"/> (the account id is the person id; the names come from MatCloud's account, a device keeps its name), its sharing lookup
/// finds the one person a share names, its layout draws the pages under <c>/Note</c>, its database carries the schema <c>matnote</c>, its MatUi (the package)
/// draws MatNote's own full pages.
/// </summary>
public sealed class CloudNoteHost(ICloudAccounts accounts, CloudPerson person, IModuleShell shell, IModuleDatabase database, IServiceProvider services) : INoteHost
{
    private static string? _sprite;

    /// <summary>The actor of the request; the account's names come from the person filter, which read the account before the page or the call (<see cref="CloudPerson"/>).</summary>
    public NoteActor? Actor
    {
        get
        {
            var current = accounts.Current;
            return Translate(current, person.Account is { } account && account.Id == current?.UserId ? account : null);
        }
    }

    public string BasePath => NoteModule.HomePath;

    public string Layout => shell.Layout;

    public NoteLook Look => new(
        "system",
        "standard",
        [.. UiAssets.Stylesheets],
        UiAssets.BootScript,
        UiAssets.Script,
        _sprite ??= ReadSprite(),
        "/favicon.svg");

    public string ConnectionString => database.ConnectionString;

    public TimeZoneInfo TimeZone => shell.TimeZone;

    /// <summary>MatCloud's limits of the module: <c>Modules:Note:MaxUploadMb</c> (50) and <c>Modules:Note:TrashDays</c> (30) of its configuration.</summary>
    public NoteLimits Limits
    {
        get
        {
            // asked when needed: the container MatCloud migrates the modules' contexts with has no configuration
            var configuration = services.GetService<IConfiguration>();
            return new(configuration?.GetValue("Modules:Note:MaxUploadMb", 50) ?? 50, configuration?.GetValue("Modules:Note:TrashDays", 30) ?? 30);
        }
    }

    /// <summary>Null: a link share is built on the address of the request, which is MatCloud's public address behind its proxy (the contract gives it only asynchronously).</summary>
    public string? PublicUrl => null;

    public async Task<NotePerson?> FindPersonAsync(string signInName, CancellationToken ct = default)
        => await accounts.FindToShareWithAsync(signInName ?? string.Empty, ct) is { } account ? Person(account) : null;

    /// <summary>MatCloud's actor as MatNote's: the browser of an account, or a device of the app <c>note</c> (its name is where a note was written).</summary>
    public static NoteActor? Translate(Actor? actor, CloudAccount? account)
        => actor is null
            ? null
            : new NoteActor(
                actor.UserId,
                account?.SignInName ?? string.Empty,
                account?.DisplayName ?? string.Empty,
                actor.IsAdmin,
                actor.DeviceId is null ? NoteChannel.Browser : NoteChannel.Device,
                actor.DeviceName);

    /// <summary>An account as a person of MatNote.</summary>
    public static NotePerson Person(CloudAccount account) => new(account.Id, account.SignInName, account.DisplayName);

    private string ReadSprite()
    {
        var file = services.GetService<IWebHostEnvironment>()?.WebRootFileProvider.GetFileInfo(UiAssets.Sprite.TrimStart('/'));
        if (file is null || !file.Exists)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(file.CreateReadStream());
        return reader.ReadToEnd();
    }
}

/// <summary>The account of the request as MatCloud gave it to the person filter (<see cref="NotePersonFilter"/>): its names for <see cref="CloudNoteHost.Actor"/>.</summary>
public sealed class CloudPerson
{
    public CloudAccount? Account { get; set; }
}
