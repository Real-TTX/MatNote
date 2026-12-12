using MatCloud.Modules;
using MatNote.Services;
using Microsoft.AspNetCore.Mvc.Filters;

namespace MatNote.CloudModule;

/// <summary>
/// The edge of MatNote in MatCloud, before every page of MatNote and every call of its API for apps: only while the app <c>note</c> is on (else 404), the pages only for
/// the browser of an account or a visitor of a link share (a device: 404), the account becomes its person of MatNote at its first visit and its names follow
/// MatCloud's at every visit (<see cref="PeopleService"/>), and its old notes of MatCloud's general sync move in once (<see cref="NoteCloudImport"/>).
/// </summary>
public sealed class NotePersonFilter(ICloudAccounts accounts, ICloudAppSwitch apps, CloudPerson person, PeopleService people, NoteCloudImport import) : IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var ct = context.HttpContext.RequestAborted;
        if (!await apps.IsEnabledAsync(NoteModule.Id, ct) || accounts.Current is { DeviceId: not null })
        {
            context.Result = new Microsoft.AspNetCore.Mvc.NotFoundResult();
            return;
        }

        if (accounts.Current is { } actor)
        {
            await ArriveAsync(actor, ct);
        }

        await next();
    }

    /// <summary>The same for a call of the API for apps or of the live list (the guard of MatCloud's device routes checked the app of a device already).</summary>
    public static async ValueTask<object?> EndpointAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var filter = http.RequestServices.GetRequiredService<NotePersonFilter>();
        if (http.RequestServices.GetRequiredService<ICloudAccounts>().Current is { } actor)
        {
            await filter.ArriveAsync(actor, http.RequestAborted);
        }

        return await next(context);
    }

    private async Task ArriveAsync(Actor actor, CancellationToken ct)
    {
        if (await accounts.FindAsync(actor.UserId, ct) is not { } account)
        {
            return;
        }

        person.Account = account;
        await people.EnsureAsync(CloudNoteHost.Person(account), ct);
        await import.RunAsync(actor, ct);
    }
}
