using MatCloud.Modules;
using MatNote.Services;

namespace MatNote.CloudModule;

/// <summary>
/// The addresses of MatCloud's old module Note lead to MatNote's pages (MatDesign docs/PRODUCT-MODULES.md section 1, "Paths"): <c>/Note/View?key=</c> and
/// <c>/Note/Edit?key=</c> carry the key of a note of the general sync, looked up in MatNote's old keys of the account (<see cref="NoteImportService.NewIdAsync"/>);
/// an unknown key, or one after 90 days, leads to the list; <c>/Note/Edit</c> without a key is a new note. <c>/Note</c> itself is MatNote's start page.
/// </summary>
public static class NoteRedirects
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        var old = routes.MapGroup(NoteModule.HomePath).RequireAuthorization().ExcludeFromDescription();
        old.MapGet("/View", (string? key, HttpContext http) => ByKeyAsync(http, key, "/Notes/View"));
        old.MapGet("/Edit", (string? key, HttpContext http) => string.IsNullOrEmpty(key) ? To(http, "/Notes/Edit") : ByKeyAsync(http, key, "/Notes/Edit"));
    }

    private static Task<IResult> To(HttpContext http, string page, object? values = null)
        => Task.FromResult(Results.Redirect(http.RequestServices.GetRequiredService<LinkGenerator>().GetPathByPage(http, page, values: values) ?? NoteModule.HomePath));

    private static async Task<IResult> ByKeyAsync(HttpContext http, string? key, string page)
    {
        var services = http.RequestServices;
        var actor = services.GetRequiredService<ICloudAccounts>().Current;
        long? found = actor is null || string.IsNullOrEmpty(key) ? null
            : await services.GetRequiredService<NoteImportService>().NewIdAsync(actor.UserId, "note", key, http.RequestAborted);
        return await (found is { } id ? To(http, page, new { id }) : To(http, "/Notes/Index"));
    }
}
