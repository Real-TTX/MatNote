using System.Globalization;
using MatCloud.Modules;
using Microsoft.AspNetCore.Mvc.Filters;

namespace MatNote.CloudModule;

/// <summary>
/// MatNote speaks the language of its host: MatCloud sets no request culture of its own (its texts are German), so MatNote's pages and endpoints take
/// <see cref="IModuleShell.Language"/> as the UI culture of the request – around the whole page with its rendering (a resource filter) and around every call
/// of MatNote's endpoints (decision D1: MatNote's catalog answers in the request's UI culture).
/// </summary>
public sealed class NoteCulture(IModuleShell shell) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        CultureInfo.CurrentUICulture = Of(shell.Language);
        await next();
    }

    public static ValueTask<object?> EndpointAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        CultureInfo.CurrentUICulture = Of(context.HttpContext.RequestServices.GetRequiredService<IModuleShell>().Language);
        return next(context);
    }

    /// <summary>The UI culture of a language (en or de; anything else English).</summary>
    public static CultureInfo Of(string? language) => language?.StartsWith("de", StringComparison.OrdinalIgnoreCase) == true ? new CultureInfo("de-DE") : new CultureInfo("en");
}
