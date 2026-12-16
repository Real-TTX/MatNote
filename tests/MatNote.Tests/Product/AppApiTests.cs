using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MatNote.Api;
using MatNote.Data;
using MatNote.Hosting;
using MatNote.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ThixNote.Domain;

namespace MatNote.Tests.Product;

/// <summary>
/// The API for apps (docs/APP-API.md) as a device of ThixNote speaks it, on a test server whose host is the fake seam (a device "ANNA-PC" of the person 1) and
/// a throwaway PostgreSQL: the change feed, writing with the revision it saw, conflicts, protected notes, folders, the old keys, the live number.
/// </summary>
public sealed class AppApiTests
{
    private static readonly JsonSerializerOptions Json = NoteApi.Json;

    private static async Task<(WebApplication App, HttpClient Client, FakeNoteHost Host)> StartAsync(string connection)
    {
        var host = new FakeNoteHost(connection) { Actor = FakeNoteHost.Alex with { Channel = NoteChannel.Device, DeviceName = "ANNA-PC" } };
        await using (var setup = await host.ServicesAsync())
        {
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<INoteHost>(host);
        builder.Services.AddMatNoteWeb();
        builder.Services.AddDataProtection();
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.MapGroup("/api/apps/v1").MapNoteAppApi();
        await app.StartAsync();
        return (app, app.GetTestClient(), host);
    }

    [Fact]
    public async Task A_device_reads_the_change_feed_writes_with_its_revision_and_keeps_a_conflict_apart()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var (app, client, _) = await StartAsync(db.ConnectionString);
        await using var _app = app;

        var me = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/me", Json);
        Assert.Equal(1, me.GetProperty("person").GetProperty("id").GetInt64());

        // a folder and a note in it
        var folder = await Post(client, "/api/apps/v1/folders", new { name = "Arbeit" });
        var created = await Post(client, "/api/apps/v1/notes", new { title = "Plan", type = "markdown", folderId = folder.GetProperty("id").GetInt64(), content = "# Plan\r\n" });
        var id = created.GetProperty("id").GetInt64();
        Assert.Equal("markdown", created.GetProperty("type").GetString());
        Assert.Equal("# Plan\r\n", created.GetProperty("content").GetString());
        Assert.Equal(NoteItems.HashOf("# Plan\r\n"), created.GetProperty("hash").GetString());
        Assert.Equal("ANNA-PC", created.GetProperty("source").GetString());

        // the feed from the start has both; from its revision nothing
        var feed = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/changes", Json);
        Assert.Single(feed.GetProperty("notes").EnumerateArray());
        Assert.Single(feed.GetProperty("folders").EnumerateArray());
        var revision = feed.GetProperty("revision").GetString();
        var empty = await client.GetFromJsonAsync<JsonElement>($"/api/apps/v1/changes?since={revision}", Json);
        Assert.Empty(empty.GetProperty("notes").EnumerateArray());

        // a change with the revision it saw; the same old revision again is a conflict, with the note as it is now
        var noteRevision = created.GetProperty("revision").GetString();
        var changed = await Put(client, $"/api/apps/v1/notes/{id}", new { content = "# Plan 2", @base = noteRevision });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var conflict = await Put(client, $"/api/apps/v1/notes/{id}", new { content = "# Plan von Gerät B", @base = noteRevision });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var body = await conflict.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal("# Plan 2", body.GetProperty("current").GetProperty("content").GetString());

        // the feed after the first revision: the change
        var later = await client.GetFromJsonAsync<JsonElement>($"/api/apps/v1/changes?since={revision}", Json);
        Assert.Equal("# Plan 2", later.GetProperty("notes")[0].GetProperty("content").GetString());

        // into the trash: the feed names it as deleted
        var afterChange = later.GetProperty("revision").GetString();
        var current = later.GetProperty("notes")[0].GetProperty("revision").GetString();
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/apps/v1/notes/{id}?base={current}")).StatusCode);
        var gone = await client.GetFromJsonAsync<JsonElement>($"/api/apps/v1/changes?since={afterChange}", Json);
        Assert.Equal(id, gone.GetProperty("deletedNotes")[0].GetInt64());
    }

    [Fact]
    public async Task A_protected_note_comes_and_goes_as_its_encrypted_file_and_plain_text_never_replaces_it()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var (app, client, _) = await StartAsync(db.ConnectionString);
        await using var _app = app;
        var file = NoteEncryption.Encrypt("Geheim", new EncryptionKey(new byte[16], new byte[32], 1000));
        var bytes = Convert.ToBase64String(file);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync("/api/apps/v1/notes", new { title = "Kaputt", type = "protected", bytes = Convert.ToBase64String("kein Schutz"u8.ToArray()) }, Json)).StatusCode);
        var created = await Post(client, "/api/apps/v1/notes", new { title = "Tagebuch", type = "protected", bytes });
        Assert.Equal("protected", created.GetProperty("type").GetString());
        Assert.Equal(bytes, created.GetProperty("bytes").GetString());
        Assert.False(created.TryGetProperty("content", out _));
        Assert.Equal(NoteItems.HashOf(file), created.GetProperty("hash").GetString());

        // an old plain copy of a device never turns it back into text
        var id = created.GetProperty("id").GetInt64();
        var plain = await Put(client, $"/api/apps/v1/notes/{id}", new { content = "Geheim (alt)", @base = created.GetProperty("revision").GetString() });
        Assert.Equal(HttpStatusCode.Conflict, plain.StatusCode);
        Assert.Equal("protected", (await plain.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("error").GetString());

        // a plain note is protected and unprotected on purpose
        var text = await Post(client, "/api/apps/v1/notes", new { title = "Offen", type = "text", content = "frei" });
        var protectedNow = await client.PostAsJsonAsync($"/api/apps/v1/notes/{text.GetProperty("id").GetInt64()}/protect", new { bytes, @base = text.GetProperty("revision").GetString() }, Json);
        Assert.Equal(HttpStatusCode.OK, protectedNow.StatusCode);
        var p = await protectedNow.Content.ReadFromJsonAsync<JsonElement>(Json);
        var back = await client.PostAsJsonAsync($"/api/apps/v1/notes/{p.GetProperty("id").GetInt64()}/unprotect", new { content = "Geheim", @base = p.GetProperty("revision").GetString() }, Json);
        var unprotected = await back.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal("markdown", unprotected.GetProperty("type").GetString());
        Assert.Equal("Geheim", unprotected.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Shared_notes_old_keys_and_the_live_number()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var (app, client, host) = await StartAsync(db.ConnectionString);
        await using var _app = app;
        using (var scope = app.Services.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            data.People.Add(new Person { Id = 2, Username = "bea", DisplayName = "Bea" });
            var note = new Note { OwnerId = 2, Title = "Von Bea", Type = NoteType.Markdown, Content = "x" };
            data.Notes.Add(note);
            await data.SaveChangesAsync();
            data.Shares.Add(new Share { Kind = ShareKind.User, OwnerId = 2, NoteId = note.Id, SharedWithUserId = 1, Permission = SharePermission.Edit });
            await data.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<NoteImportService>().ImportAsync(1, NoteImportService.MatCloudNote, [],
                [new NoteImportItem("guid-1", NoteItems.Serialize(new NoteData("Alt.md", "alt")), DateTime.UtcNow)]);
        }

        var shared = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/shared", Json);
        var first = shared.GetProperty("notes")[0];
        Assert.Equal("Von Bea", first.GetProperty("title").GetString());
        Assert.Equal("Bea", first.GetProperty("owner").GetString());
        Assert.Equal("edit", first.GetProperty("permission").GetString());

        var feed = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/changes", Json);
        Assert.Equal(["Alt"], feed.GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("title").GetString()));

        var keys = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/legacy-ids", Json);
        Assert.Equal("guid-1", keys.GetProperty("ids")[0].GetProperty("oldKey").GetString());

        // a change by the device raises the person's live number
        var signals = app.Services.GetRequiredService<NoteSignals>();
        var before = signals.Latest(1);
        await Post(client, "/api/apps/v1/notes", new { title = "Neu", content = "y" });
        Assert.True(signals.Latest(1) > before);
        Assert.True(await signals.WaitAsync(1, before, TimeSpan.FromMilliseconds(50), CancellationToken.None) > before);
    }

    [Fact]
    public async Task An_app_shares_with_a_person_by_name_and_by_link_changes_and_stops_it_and_sees_folders_shared_with_it()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var (app, client, host) = await StartAsync(db.ConnectionString);
        await using var _app = app;
        host.Accounts["alex"] = new NotePerson(1, "alex", "Alex");

        var me = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/me", Json);
        Assert.Equal("matnote", me.GetProperty("server").GetProperty("kind").GetString());
        Assert.Contains("shares", me.GetProperty("features").EnumerateArray().Select(f => f.GetString()));

        var note = await Post(client, "/api/apps/v1/notes", new { title = "Prompts", type = "markdown", content = "# Prompts" });
        var noteId = note.GetProperty("id").GetInt64();

        // a person by the exact sign-in name; an unknown name and the person themself are refused at the field, nobody is listed
        var unknown = await client.PostAsJsonAsync("/api/apps/v1/shares", new { noteId, kind = "person", userName = "be" }, Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal("userName", (await unknown.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("field").GetString());
        var self = await client.PostAsJsonAsync("/api/apps/v1/shares", new { noteId, kind = "person", userName = "alex" }, Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, self.StatusCode);
        var person = await Post(client, "/api/apps/v1/shares", new { noteId, kind = "person", userName = "bea", permission = "edit" });
        Assert.Equal("person", person.GetProperty("kind").GetString());
        Assert.Equal("Bea", person.GetProperty("name").GetString());
        Assert.Equal("edit", person.GetProperty("permission").GetString());

        // the same person again is the same share, changed
        var again = await Post(client, "/api/apps/v1/shares", new { noteId, kind = "person", userName = "bea", permission = "read" });
        Assert.Equal(person.GetProperty("id").GetInt64(), again.GetProperty("id").GetInt64());
        Assert.Equal("read", again.GetProperty("permission").GetString());

        // a link with a password and an end; a day in the past and a short password are refused
        var until = DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync("/api/apps/v1/shares", new { noteId, kind = "link", password = "abc" }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync("/api/apps/v1/shares", new { noteId, kind = "link", until = "2020-01-01" }, Json)).StatusCode);
        var link = await Post(client, "/api/apps/v1/shares", new { noteId, kind = "link", label = "Team", password = "geheim", until, allowDownload = false });
        Assert.True(link.GetProperty("hasPassword").GetBoolean());
        Assert.False(link.GetProperty("allowDownload").GetBoolean());
        Assert.Equal(until, link.GetProperty("until").GetString());
        Assert.Contains("/s/", link.GetProperty("url").GetString());

        var list = await client.GetFromJsonAsync<JsonElement>($"/api/apps/v1/notes/{noteId}/shares", Json);
        Assert.Equal(2, list.GetProperty("shares").GetArrayLength());
        Assert.Contains("myShares", me.GetProperty("features").EnumerateArray().Select(f => f.GetString()));

        // every share of the person's own, with the title of what is shared (newest first)
        var mine = (await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/shares", Json)).GetProperty("shares").EnumerateArray().ToList();
        Assert.Equal([link.GetProperty("id").GetInt64(), person.GetProperty("id").GetInt64()], mine.Select(s => s.GetProperty("id").GetInt64()));
        Assert.All(mine, s => Assert.Equal("Prompts", s.GetProperty("title").GetString()));
        Assert.False(list.GetProperty("shares")[0].TryGetProperty("title", out _));

        // a change names only what changes; the password can go
        var linkId = link.GetProperty("id").GetInt64();
        var changed = await (await Put(client, $"/api/apps/v1/shares/{linkId}", new { removePassword = true, until = string.Empty })).Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.False(changed.GetProperty("hasPassword").GetBoolean());
        Assert.False(changed.TryGetProperty("until", out _));
        Assert.Equal("Team", changed.GetProperty("label").GetString());
        Assert.False(changed.GetProperty("allowDownload").GetBoolean());

        // stopped: gone from the list; a share of somebody else, and somebody else's note, answer 404
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/apps/v1/shares/{linkId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/apps/v1/shares/{linkId}")).StatusCode);
        Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/apps/v1/notes/{noteId}/shares", Json)).GetProperty("shares").EnumerateArray());

        long beaNote;
        using (var scope = app.Services.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var top = new Folder { OwnerId = 2, Name = "Projekte" };
            data.Folders.Add(top);
            await data.SaveChangesAsync();
            var sub = new Folder { OwnerId = 2, Name = "Alt", ParentId = top.Id };
            data.Folders.Add(sub);
            await data.SaveChangesAsync();
            var inside = new Note { OwnerId = 2, FolderId = sub.Id, Title = "Im Ordner", Type = NoteType.Markdown, Content = "x" };
            data.Notes.Add(inside);
            await data.SaveChangesAsync();
            data.Shares.Add(new Share { Kind = ShareKind.User, OwnerId = 2, FolderId = top.Id, SharedWithUserId = 1, Permission = SharePermission.Read });
            await data.SaveChangesAsync();
            beaNote = inside.Id;
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/apps/v1/notes/{beaNote}/shares")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/apps/v1/shares", new { noteId = beaNote, kind = "link" }, Json)).StatusCode);

        // what Bea shares: her folder as a tree, the note in its subfolder, her display name only
        var shared = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/shared", Json);
        var folders = shared.GetProperty("folders").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.False(folders["Projekte"].TryGetProperty("parentId", out _));
        Assert.Equal(folders["Projekte"].GetProperty("id").GetInt64(), folders["Alt"].GetProperty("parentId").GetInt64());
        Assert.Equal("Bea", folders["Alt"].GetProperty("owner").GetString());
        Assert.Equal("read", folders["Alt"].GetProperty("permission").GetString());
        var item = Assert.Single(shared.GetProperty("notes").EnumerateArray());
        Assert.Equal(folders["Alt"].GetProperty("id").GetInt64(), item.GetProperty("folderId").GetInt64());

        // a note in the trash: its share leaves the list of all shares
        var current = await client.GetFromJsonAsync<JsonElement>($"/api/apps/v1/notes/{noteId}", Json);
        Assert.True((await client.DeleteAsync($"/api/apps/v1/notes/{noteId}?base={current.GetProperty("revision").GetString()}")).IsSuccessStatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/shares", Json)).GetProperty("shares").EnumerateArray());
    }

    private static async Task<JsonElement> Post(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body, Json);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Json);
    }

    private static Task<HttpResponseMessage> Put(HttpClient client, string url, object body) => client.PutAsJsonAsync(url, body, Json);
}
