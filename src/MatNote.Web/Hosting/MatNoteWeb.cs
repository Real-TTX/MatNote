using MatNote.Data;
using MatNote.Localization;
using MatNote.Services;
using MatNote.Services.Drive;
using MatNote.Services.Export;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Razor.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace MatNote.Hosting;

/// <summary>
/// What a host does to carry MatNote (MatDesign docs/PRODUCT-MODULES.md section 1, MatNote docs/CLOUD-MODULE.md 1.6): register its services next to its own
/// <see cref="INoteHost"/>, run its migrations, add its page conventions. The pages come with the assembly (Razor class library); the host draws its layout
/// with the partials <c>_NoteHead</c>, <c>_NoteShell</c> and (for its menu) <c>_NoteMenu</c>.
/// </summary>
public static class MatNoteWeb
{
    /// <summary>MatNote's services. The host registers its <see cref="INoteHost"/> (scoped) itself.</summary>
    public static IServiceCollection AddMatNoteWeb(this IServiceCollection services, Action<NoteAddresses>? addresses = null)
    {
        var where = new NoteAddresses();
        addresses?.Invoke(where);
        services.AddSingleton(where);
        services.AddSingleton<NoteSignals>();
        services.AddHttpContextAccessor();
        // the views' L: MatNote's own catalog, in the UI culture the host gave the request (a host's own localizers stay untouched)
        services.AddSingleton<IStringLocalizer<SharedResource>, CatalogLocalizer<SharedResource>>();
        services.AddDbContext<NoteDb>((sp, o) => NoteDb.Use(o, sp.GetRequiredService<INoteHost>().ConnectionString));
        services.AddScoped<CurrentPerson>();
        services.AddScoped<Clock>();
        services.AddScoped<NoteLinks>();
        services.AddSingleton<PeopleService.Cache>();
        services.AddScoped<PeopleService>();
        services.AddScoped<PersonDataService>();
        services.AddScoped<AccessService>();
        services.AddSingleton<PasswordService>();
        services.AddScoped<MenuService>();
        services.AddScoped<FolderService>();
        services.AddScoped<NoteVersionService>();
        services.AddScoped<NoteService>();
        services.AddScoped<ProtectedNotes>();
        services.AddScoped<NoteImportService>();
        services.AddScoped<Services.Apps.NoteAppService>();
        services.AddScoped<Services.Apps.AppShareService>();
        services.AddScoped<AttachmentService>();
        services.AddScoped<FolderImporter>();
        services.AddScoped<DuplicateService>();
        services.AddScoped<MarkdownConversionService>();
        services.AddScoped<ShareService>();
        services.AddScoped<PublicShareAccess>();
        services.AddScoped<NoteHousekeeping>();
        services.AddSingleton<DriveWake>();
        services.AddSingleton<DriveSignIns>();
        services.AddSingleton<IDriveClients, HttpDriveClients>();
        services.AddScoped<DriveConnectionService>();
        services.AddHttpClient(HttpDriveClient.HttpClientName, c => (c.Timeout, c.MaxResponseContentBufferSize) = (TimeSpan.FromSeconds(60), 16 * 1024 * 1024))
            .ConfigurePrimaryHttpMessageHandler(DriveSignIns.Handler)
            .RemoveAllLoggers(); // an address holds the name of a file
        if (where.DriveConnections)
        {
            services.AddHostedService<DriveSyncWorker>();
        }

        services.AddScoped<PersonPageFilter>();
        services.AddExport();
        return services;
    }

    /// <summary>
    /// MatNote's page conventions: the person of the host is made known to MatNote before a page of MatNote runs (<see cref="PersonPageFilter"/>), and the link shares
    /// (<c>/s/…</c>) can be seen without an account. The host adds them to its <c>AddRazorPages</c>.
    /// </summary>
    public static void AddMatNotePages(this PageConventionCollection conventions)
    {
        var mine = PageNames.ToHashSet(StringComparer.Ordinal);
        conventions.AddFolderApplicationModelConvention("/", model =>
        {
            if (mine.Contains(model.ViewEnginePath))
            {
                model.Filters.Add(new ServiceFilterAttribute(typeof(PersonPageFilter)));
            }
        });
        conventions.AllowAnonymousToFolder("/Public");

        // the start page of MatNote is the host's start page (the standalone MatNote at "/")
        conventions.AddPageRoute("/Notes/Home", string.Empty);
    }

    /// <summary>The endpoints of MatNote's pages (the live list, behind the host's sign-in) at <see cref="NoteAddresses.BrowserApi"/>. The API for apps the host maps itself
    /// behind its device tokens (<see cref="Api.NoteApi.MapNoteAppApi"/>).</summary>
    public static void MapMatNoteWeb(this IEndpointRouteBuilder routes)
        => Api.NoteApi.MapNoteBrowserApi(routes, routes.ServiceProvider.GetRequiredService<NoteAddresses>().BrowserApi);

    /// <summary>Runs MatNote's migrations (schema matnote, history matnote.__EFMigrationsHistory) on the host's database.</summary>
    public static async Task MigrateMatNoteAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<NoteDb>().Database.MigrateAsync(ct);
    }

    /// <summary>MatNote's start page: <c>/Notes/Home</c>, also at the host's base path (<c>/</c> in the standalone MatNote, <c>/Note</c> in MatCloud).</summary>
    public const string HomePage = "/Notes/Home";

    /// <summary>The Razor Pages of MatNote.Web, as page names (<c>/Notes/View</c>, <c>/Public/Share</c>): what a host serves of MatNote, and checks against its own pages.</summary>
    public static IReadOnlyList<string> PageNames { get; } = [.. new RazorCompiledItemLoader().LoadItems(typeof(MatNoteWeb).Assembly)
        .Where(i => i.Kind == "mvc.1.0.razor-page" && i.Identifier.StartsWith("/Pages/", StringComparison.Ordinal))
        .Select(i => i.Identifier["/Pages".Length..^".cshtml".Length])
        .Order(StringComparer.Ordinal)];

    /// <summary>
    /// Serves MatNote's pages under a base path (<paramref name="prefix"/>, e.g. <c>Note</c>: <c>/Note/Notes/View</c>) and leaves the host's own pages alone; links made
    /// with <c>asp-page</c>/<c>Url.Page</c> follow, and <see cref="NoteLinks"/> builds the rest from <see cref="INoteHost.BasePath"/>. A host at <c>/</c> (the standalone
    /// MatNote) adds none.
    /// </summary>
    public static void PrefixPages(this PageConventionCollection conventions, string prefix)
    {
        var mine = PageNames.ToHashSet(StringComparer.Ordinal);
        var trimmed = prefix.Trim('/');
        conventions.AddFolderRouteModelConvention("/", model =>
        {
            if (!mine.Contains(model.ViewEnginePath))
            {
                return;
            }

            foreach (var selector in model.Selectors)
            {
                // the pages name their routes from the root (@page "/Notes/View"): the prefix goes in front of the path
                if (selector.AttributeRouteModel is { } route)
                {
                    var path = (route.Template ?? string.Empty).TrimStart('~').TrimStart('/');
                    route.Template = path.Length == 0 ? trimmed : trimmed + "/" + path;
                }
            }

            // MatNote's start page is also the base path itself (/Note): no page of MatNote names "/", which is the host's
            if (model.ViewEnginePath == HomePage)
            {
                model.Selectors.Add(new SelectorModel { AttributeRouteModel = new AttributeRouteModel { Template = trimmed } });
            }
        });
    }
}

/// <summary>Before a page of MatNote runs: the person of the host has a row in <c>matnote."Person"</c> with the names the host has now.</summary>
public sealed class PersonPageFilter(INoteHost host, PeopleService people) : IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        if (host.Actor is { } actor)
        {
            await people.EnsureAsync(actor, context.HttpContext.RequestAborted);
        }

        await next();
    }
}
