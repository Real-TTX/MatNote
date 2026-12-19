using MatCloud.Modules;
using MatNote.Api;
using MatNote.Data;
using MatNote.Hosting;
using MatNote.Services;
using MatNote.Services.Drive;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace MatNote.CloudModule;

/// <summary>
/// MatNote in MatCloud (MatDesign docs/PRODUCT-MODULES.md, docs/CLOUD-MODULE.md step 3): the module <c>note</c> is MatNote.Web, hosted a second time. This adapter only
/// translates: MatCloud's accounts become MatNote's people (<see cref="CloudNoteHost"/>), MatNote.Web's pages live under <c>/Note</c>, its API for apps under
/// <c>/api/v1/note</c> behind MatCloud's device tokens of the app <c>note</c> (docs/APP-API.md), its live list under <c>/live/note</c>. Usage and erasure are
/// MatNote's. The items of the old module (the general sync of <c>note</c>) move into MatNote at the first visit of an account (<see cref="NoteCloudImport"/>);
/// the app keeps no collection of the general sync (<see cref="SyncCollections"/>): ThixNote speaks MatNote's API.
/// </summary>
public sealed class NoteModule : ICloudModule
{
    public const string Id = "note";

    public const string HomePath = "/Note";

    public string AppId => Id;

    public string Home => HomePath;

    public string Icon => "file-text";

    public string MenuTitle => "Notizen";

    public string MenuPartial => "_NoteCloudMenu";

    /// <summary>Files of notes and attachments up to MatNote's limit (the host's default body limit is smaller).</summary>
    public long? MaxRequestBodyBytes => 600L * 1024 * 1024;

    public IReadOnlyList<string> SyncCollections => [];

    /// <summary>MatNote's own stylesheet after MatCloud's MatUi (its scripts come with its pages' layout, _NoteLayout).</summary>
    public IReadOnlyList<string> Stylesheets => ["/_content/MatNote.Web/css/app.css"];

    public IReadOnlyList<Type> DbContexts => [typeof(NoteDb)];

    /// <summary>"In MatNote öffnen" at the Markdown files and the protected notes of the Drive: a file that is a note opens the note, another one can be copied into the
    /// notes (Pages/NoteFile/Open). Never the click on a file (rank 0): that shows it, as the Drive does.</summary>
    public IReadOnlyList<FileHandler> FileHandlers => [new("note.markdown", "MatNote", ["md", "txts"], FileAction.View, HomePath + "/File", Icon)];

    public void AddServices(IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<CloudPerson>();
        services.AddScoped<INoteHost, CloudNoteHost>();
        services.AddMatNoteWeb(o =>
        {
            o.BrowserApi = "/live/note";
            o.AppApi = "/api/v1/note";
            o.ServerKind = "matcloud";

            // the notes as files on the Drive of the account (docs/DRIVE.md step 5). Not "MatNote": that is the folder a MatNote server of the same person takes
            o.DriveConnections = true;
            o.HostDrive = true;
            o.DriveFolder = "Notizen";
        });
        services.AddSingleton<IDriveClients, CloudDriveClients>();
        services.AddScoped<NoteCloudImport>();
        services.AddScoped<NotePersonFilter>();
        services.AddScoped<NoteCulture>();
    }

    public void ConfigurePages(PageConventionCollection conventions)
    {
        conventions.PrefixPages(HomePath);
        var mine = MatNoteWeb.PageNames.ToHashSet(StringComparer.Ordinal);
        conventions.AddFolderApplicationModelConvention("/", model =>
        {
            if (mine.Contains(model.ViewEnginePath))
            {
                model.Filters.Add(new Microsoft.AspNetCore.Mvc.ServiceFilterAttribute(typeof(NoteCulture)));
                model.Filters.Add(new Microsoft.AspNetCore.Mvc.ServiceFilterAttribute(typeof(NotePersonFilter)));
            }
        });

        // a link share is seen without an account (MatNote's pages under /Public)
        conventions.AllowAnonymousToFolder("/Public");
    }

    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        // MatNote's endpoints in the host's language (NoteCulture), the person known before (NotePersonFilter)
        var mine = routes.MapGroup(string.Empty).AddEndpointFilter(NoteCulture.EndpointAsync);
        mine.MapNoteBrowserApi("/live/note").AddEndpointFilter(NotePersonFilter.EndpointAsync);
        var devices = routes.ServiceProvider.GetRequiredService<IDeviceRoutes>();
        devices.ForApp(mine.MapGroup("/api/v1/note"), Id).AddEndpointFilter(NotePersonFilter.EndpointAsync).MapNoteAppApi();
        NoteRedirects.Map(routes);
    }

    public async Task<int> MaintainAsync(IServiceProvider services, CancellationToken ct)
    {
        var cleaned = await services.GetRequiredService<NoteHousekeeping>().RunOnceAsync(ct);
        var removed = await services.GetRequiredService<NoteCloudImport>().RemoveOldItemsAsync(ct);
        return cleaned.Notes + cleaned.Folders + cleaned.Tags + cleaned.Shares + removed;
    }

    public async Task DeleteDataAsync(IServiceProvider services, long userId, CancellationToken ct)
    {
        await services.GetRequiredService<PersonDataService>().PurgeAsync(userId, ct);
        await services.GetRequiredService<IGeneralSync>().DeleteAsync(userId, Id, ct);
    }

    public async Task<AppUsage> UsageAsync(IServiceProvider services, long userId, CancellationToken ct)
        => Add(await services.GetRequiredService<PersonDataService>().UsageAsync(userId, ct), await services.GetRequiredService<IGeneralSync>().UsageAsync(userId, Id, ct));

    public async Task<AppUsage> TotalUsageAsync(IServiceProvider services, CancellationToken ct)
        => Add(await services.GetRequiredService<PersonDataService>().UsageAsync(null, ct), await services.GetRequiredService<IGeneralSync>().TotalUsageAsync(Id, ct));

    /// <summary>MatNote's rows and bytes plus what the old items of the general sync still take (until they are removed).</summary>
    private static AppUsage Add((long Items, long Bytes, DateTime? LastChange) mine, AppUsage old)
        => new(mine.Items + old.Items, mine.Bytes + old.Bytes,
            mine.LastChange is null ? old.LastChange : old.LastChange is null || mine.LastChange > old.LastChange ? mine.LastChange : old.LastChange);
}
