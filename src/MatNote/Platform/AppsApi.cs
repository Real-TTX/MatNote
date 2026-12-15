using System.Text.Json;
using System.Threading.RateLimiting;
using MatNote.Api;
using MatNote.Hosting;
using MatNote.Services;
using MatNote.Services.Devices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;

namespace MatNote.Platform;

/// <summary>
/// The API for apps of the standalone MatNote (MatNote docs/CLOUD-MODULE.md 6.1, docs/APP-API.md) at <see cref="NoteAddresses.AppApi"/> (<c>/api/apps/v1</c>): the
/// shell's sign-in of a device (<c>device/start</c>, <c>device/poll</c>, without a token) and MatNote.Web's calls behind the shell's bearer scheme
/// (<see cref="AppTokenHandler"/>, tokens <c>mno_…</c>). The sign-in is the shell's, the calls are the product's: another host maps the same calls behind its own devices.
/// </summary>
public static class AppsApi
{
    /// <summary>The rate limit of the sign-in (start and poll): per address.</summary>
    public const string SignInPolicy = "appsignin";

    /// <summary>The rate limit of the calls: per token.</summary>
    public const string CallPolicy = "appcalls";

    private sealed record StartInput(string? Client, string? DeviceName);

    private sealed record PollInput(string? DeviceCode);

    /// <summary>The sign-in: 30 a minute per address (start and a poll every 3 s); the calls: 600 a minute per token.</summary>
    public static void AddAppsRateLimits(this RateLimiterOptions o)
    {
        o.AddPolicy(SignInPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        o.AddPolicy(CallPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
            AppDeviceService.Hash(http.Request.Headers.Authorization.ToString()),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        o.OnRejected = async (context, ct) =>
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await context.HttpContext.Response.WriteAsJsonAsync(new { error = "rate_limited", message = "Too many requests. Please wait a moment." }, NoteApi.Json, ct);
        };
    }

    public static void MapAppsApi(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup(routes.ServiceProvider.GetRequiredService<NoteAddresses>().AppApi);

        api.MapPost("/device/start", async (HttpContext http, AppDeviceService devices, ConfigStore<AppConfig> config) =>
        {
            if (await BodyAsync<StartInput>(http) is not { } body)
            {
                return BadBody();
            }

            var url = string.IsNullOrWhiteSpace(config.Value.PublicBaseUrl) ? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}" : config.Value.PublicBaseUrl;
            return Results.Json(await devices.StartAsync(body.Client, body.DeviceName, url, http.RequestAborted), NoteApi.Json);
        }).AllowAnonymous().RequireRateLimiting(SignInPolicy);

        api.MapPost("/device/poll", async (HttpContext http, AppDeviceService devices) =>
        {
            if (await BodyAsync<PollInput>(http) is not { } body)
            {
                return BadBody();
            }

            var poll = await devices.PollAsync(body.DeviceCode, http.RequestAborted);
            return poll.State switch
            {
                DevicePollState.Pending => Error(StatusCodes.Status428PreconditionRequired, "authorization_pending", "Waiting until the person allows the device."),
                DevicePollState.Token => Results.Json(new { token = poll.Token, accountName = poll.AccountName }, NoteApi.Json),
                DevicePollState.Denied => Error(StatusCodes.Status400BadRequest, "access_denied", "The device was denied."),
                _ => Error(StatusCodes.Status400BadRequest, "expired_token", "The code expired. Please start the sign-in again."),
            };
        }).AllowAnonymous().RequireRateLimiting(SignInPolicy);

        // the product's calls: only with a token of a device, never with the cookie of a browser; the person of MatNote is made (or renamed) before each call
        var policy = new AuthorizationPolicyBuilder(AppTokenHandler.SchemeName).RequireAuthenticatedUser().Build();
        var calls = api.MapGroup(string.Empty).RequireAuthorization(policy).RequireRateLimiting(CallPolicy).AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            if (services.GetRequiredService<INoteHost>().Actor is { } actor)
            {
                await services.GetRequiredService<PeopleService>().EnsureAsync(actor, context.HttpContext.RequestAborted);
            }

            return await next(context);
        });
        calls.MapNoteAppApi();
    }

    private static async Task<T?> BodyAsync<T>(HttpContext http)
        where T : class
    {
        try
        {
            return await http.Request.ReadFromJsonAsync<T>(NoteApi.Json, http.RequestAborted);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static IResult BadBody() => Error(StatusCodes.Status400BadRequest, "invalid_body", "The body must be a JSON object.");

    private static IResult Error(int status, string error, string message) => Results.Json(new { error, message }, NoteApi.Json, statusCode: status);
}
