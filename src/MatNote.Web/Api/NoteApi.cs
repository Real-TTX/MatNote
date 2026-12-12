using System.Text.Json;
using System.Text.Json.Serialization;
using MatNote.Services;
using MatNote.Services.Apps;
using Microsoft.AspNetCore.Mvc;

namespace MatNote.Api;

/// <summary>
/// MatNote's endpoints (docs/APP-API.md). The host maps them where it wants (<see cref="NoteAddresses"/>) and puts its guard in front: the browser's endpoints
/// behind its sign-in (<see cref="MapNoteBrowserApi"/>), the API for apps behind its device tokens (<see cref="MapNoteAppApi"/>: the standalone MatNote has no
/// device sign-in yet, MatCloud maps it under <c>/api/v1/note</c> with its token of the app <c>note</c>). They are thin: every rule is in
/// <see cref="NoteAppService"/> and the services below it.
/// </summary>
public static class NoteApi
{
    /// <summary>JSON of the API: camelCase, nulls left out, letters as they are.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>What the pages ask with the browser's cookie: the live list (<c>GET revision?since=&amp;timeout=</c>, a long poll on <see cref="NoteSignals"/>).</summary>
    public static RouteGroupBuilder MapNoteBrowserApi(this IEndpointRouteBuilder routes, string prefix)
    {
        var group = routes.MapGroup(prefix).RequireAuthorization();
        group.MapGet("/revision", async (HttpContext http, CurrentPerson me, NoteSignals signals, long? since, int? timeout) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (me.Id is not { } id)
            {
                return Results.Unauthorized();
            }

            try
            {
                var latest = await signals.WaitAsync(id, since ?? 0, WaitTime(timeout), http.RequestAborted);
                return Results.Json(new { latest }, Json);
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
        });
        return group;
    }

    /// <summary>The API for apps on a group the host guards (who calls is the host's <see cref="NoteActor"/> of the request).</summary>
    public static IEndpointRouteBuilder MapNoteAppApi(this IEndpointRouteBuilder group)
    {
        group.MapGet("/me", (CurrentPerson me, INoteHost host) => Results.Json(new
        {
            api = 1,
            person = new { id = me.RequiredId, name = me.DisplayName },
            maxUploadMb = host.Limits.MaxUploadMb,
            types = new[] { "markdown", "text", "protected" },
        }, Json));

        group.MapGet("/changes", async (NoteAppService app, string? since, CancellationToken ct) => Results.Json(await app.ChangesAsync(since, ct), Json));
        group.MapGet("/ids", async (NoteAppService app, CancellationToken ct) =>
        {
            var (notes, folders) = await app.IdsAsync(ct);
            return Results.Json(new { notes, folders }, Json);
        });
        group.MapGet("/shared", async (NoteAppService app, CancellationToken ct) => Results.Json(new { notes = await app.SharedAsync(ct) }, Json));
        group.MapGet("/legacy-ids", async (NoteAppService app, CancellationToken ct)
            => Results.Json(new { ids = (await app.LegacyIdsAsync(ct)).Select(l => new { kind = l.Kind, oldKey = l.OldKey, newId = l.NewId }) }, Json));

        group.MapGet("/notes/{id:long}", async (NoteAppService app, long id, CancellationToken ct) => Answer(await app.GetAsync(id, ct)));
        group.MapPost("/notes", async (NoteAppService app, [FromBody] AppNoteInput input, CancellationToken ct) => Answer(await app.CreateAsync(input, ct)));
        group.MapPut("/notes/{id:long}", async (NoteAppService app, long id, [FromBody] AppNoteInput input, CancellationToken ct) => Answer(await app.UpdateAsync(id, input, ct)));
        group.MapDelete("/notes/{id:long}", async (NoteAppService app, long id, string? @base, CancellationToken ct) => Answer(await app.DeleteAsync(id, @base, ct)));
        group.MapPost("/notes/{id:long}/protect", async (NoteAppService app, long id, [FromBody] AppNoteInput input, CancellationToken ct) => Answer(await app.ProtectAsync(id, input, ct)));
        group.MapPost("/notes/{id:long}/unprotect", async (NoteAppService app, long id, [FromBody] AppNoteInput input, CancellationToken ct) => Answer(await app.UnprotectAsync(id, input, ct)));

        group.MapPost("/folders", async (NoteAppService app, [FromBody] AppFolderInput input, CancellationToken ct) => Answer(await app.CreateFolderAsync(input, ct)));
        group.MapPut("/folders/{id:long}", async (NoteAppService app, long id, [FromBody] AppFolderInput input, CancellationToken ct) => Answer(await app.UpdateFolderAsync(id, input, ct)));
        group.MapDelete("/folders/{id:long}", async (NoteAppService app, long id, CancellationToken ct) => Answer(await app.DeleteFolderAsync(id, ct)));
        return group;
    }

    /// <summary>The time a long poll waits: 1 to 60 seconds, 25 when the page names none.</summary>
    public static TimeSpan WaitTime(int? seconds) => TimeSpan.FromSeconds(Math.Clamp(seconds ?? 25, 1, 60));

    private static IResult Answer<T>(AppResult<T> result)
        => result.Status < 300
            ? Results.Json(result.Value, Json, statusCode: result.Status)
            : Results.Json(new { error = result.Error, message = result.Message, field = result.Field, current = result.Current }, Json, statusCode: result.Status);
}
