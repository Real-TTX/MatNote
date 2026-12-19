using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using MatCloud.Modules;
using MatNote.Data;
using MatNote.Hosting;
using MatNote.Services.Drive;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ThixNote.Domain;

namespace MatNote.CloudModule.Tests;

/// <summary>
/// MatNote's adapter as MatCloud hosts it (docs/CLOUD-MODULE.md step 3): the host's services are fakes of the contract (<see cref="FakeCloud"/>), the module registers
/// itself and maps its endpoints as MatCloud does, on a test server and a throwaway PostgreSQL. It proves the translation only; MatNote.Web's rules are its own tests.
/// </summary>
public sealed class NoteModuleTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Actor Anna = new(7, false, DeviceId: 3, DeviceName: "ANNA-PC", App: "note");

    /// <summary>Rule 3 of PRODUCT-MODULES.md section 1a: the adapter references nothing of MatCloud but the contract, and the product nothing of MatCloud at all.</summary>
    [Fact]
    public void The_adapter_references_only_the_contract_the_toolkit_and_the_product()
    {
        var adapter = typeof(NoteModule).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.Contains("MatCloud.Modules", adapter);
        Assert.Contains("MatNote.Web", adapter);
        Assert.DoesNotContain(adapter, a => a.StartsWith("MatCloud", StringComparison.Ordinal) && a != "MatCloud.Modules");
        Assert.DoesNotContain(typeof(NoteDb).Assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("MatCloud", StringComparison.Ordinal));
        var module = new NoteModule();
        Assert.Equal("note", module.AppId);
        Assert.Empty(module.SyncCollections);
        Assert.Equal([typeof(NoteDb)], module.DbContexts);
        Assert.All(module.Stylesheets, s => Assert.StartsWith("/_content/MatNote.Web/", s));
    }

    [Fact]
    public void MatClouds_actor_becomes_MatNotes()
    {
        var account = new CloudAccount(7, "anna@example.com", "Anna", false, true);
        var device = CloudNoteHost.Translate(Anna, account)!;
        Assert.Equal(7, device.PersonId);
        Assert.Equal(NoteChannel.Device, device.Channel);
        Assert.Equal("ANNA-PC", device.DeviceName);
        Assert.Equal("anna@example.com", device.SignInName);
        var browser = CloudNoteHost.Translate(new Actor(7, true), account)!;
        Assert.Equal(NoteChannel.Browser, browser.Channel);
        Assert.True(browser.IsAdmin);
        Assert.Null(CloudNoteHost.Translate(null, account));
    }

    [Fact]
    public async Task A_device_finds_its_old_notes_moved_into_MatNote_once_and_speaks_MatNotes_API()
    {
        if (TestDb.Admin() is not { } server)
        {
            return;
        }

        await using var db = await TestDb.CreateAsync(server);
        var cloud = new FakeCloud(db.ConnectionString) { Current = Anna };
        cloud.Accounts[7] = new CloudAccount(7, "anna@example.com", "Anna", false, true);
        cloud.Put(7, "folders", "Arbeit", "{}");
        cloud.Put(7, "notes", "guid-1", NoteItems.Serialize(new NoteData("Arbeit/Plan.md", "# Plan")));
        cloud.Put(7, "notes", "guid-2", NoteItems.Serialize(new NoteData("Tagebuch.txts", null, Convert.ToBase64String(NoteEncryption.Encrypt("x", new EncryptionKey(new byte[16], new byte[32], 1000))))));
        cloud.Put(7, "notes", "guid-3", null, deleted: true);
        await using var app = await StartAsync(cloud);
        var client = app.GetTestClient();

        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/note/me", Json);
        Assert.Equal("Anna", me.GetProperty("person").GetProperty("name").GetString());

        var feed = await client.GetFromJsonAsync<JsonElement>("/api/v1/note/changes", Json);
        Assert.Equal(["Plan", "Tagebuch"], feed.GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("title").GetString()).Order());
        Assert.Equal("protected", feed.GetProperty("notes").EnumerateArray().Single(n => n.GetProperty("title").GetString() == "Tagebuch").GetProperty("type").GetString());
        Assert.Equal(1, cloud.Changes); // once, under the lock of the account's stream

        var keys = await client.GetFromJsonAsync<JsonElement>("/api/v1/note/legacy-ids", Json);
        Assert.Contains(keys.GetProperty("ids").EnumerateArray(), k => k.GetProperty("oldKey").GetString() == "guid-1");

        // a note written by the device keeps its name; the old items stay where they are
        var made = await client.PostAsJsonAsync("/api/v1/note/notes", new { title = "Neu", type = "text", content = "y" }, Json);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.Equal("ANNA-PC", (await made.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("source").GetString());
        Assert.Equal(4, cloud.Items.Count);

        // the old address of a note leads to MatNote's page under /Note
        cloud.Current = new Actor(7, false);
        var redirect = await client.GetAsync("/Note/View?key=guid-1");
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Matches("^/Note/Notes/View\\?id=\\d+$", redirect.Headers.Location!.OriginalString);
        Assert.Equal("/Note/Notes", (await client.GetAsync("/Note/View?key=unknown")).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Usage_housekeeping_and_erasure_are_MatNotes()
    {
        if (TestDb.Admin() is not { } server)
        {
            return;
        }

        await using var db = await TestDb.CreateAsync(server);
        var cloud = new FakeCloud(db.ConnectionString) { Current = Anna };
        cloud.Accounts[7] = new CloudAccount(7, "anna@example.com", "Anna", false, true);
        cloud.Put(7, "notes", "guid-1", NoteItems.Serialize(new NoteData("Plan.md", "# Plan")));
        await using var app = await StartAsync(cloud);
        var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/note/me")).StatusCode);

        var module = new NoteModule();
        using (var scope = app.Services.CreateScope())
        {
            var usage = await module.UsageAsync(scope.ServiceProvider, 7, CancellationToken.None);
            Assert.True(usage.Items >= 2 && usage.Bytes > 0, $"{usage.Items} items, {usage.Bytes} bytes");

            // 90 days after the move the old items go
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            await data.NoteImports.ExecuteUpdateAsync(s => s.SetProperty(i => i.CreateDate, DateTime.UtcNow.AddDays(-91)));
            await module.MaintainAsync(scope.ServiceProvider, CancellationToken.None);
            Assert.Contains((7L, "note"), cloud.Deleted);
            Assert.Empty(cloud.Items);
            Assert.NotNull((await data.NoteImports.SingleAsync()).SourceRemovedDate);
        }

        using (var scope = app.Services.CreateScope())
        {
            await module.DeleteDataAsync(scope.ServiceProvider, 7, CancellationToken.None);
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            Assert.False(await data.Notes.IgnoreQueryFilters().AnyAsync());
            Assert.False(await data.People.AnyAsync());
        }
    }

    /// <summary>docs/DRIVE.md step 5: the notes are files on the Drive of the account, both ways, without a sign-in and without the person.</summary>
    [Fact]
    public async Task The_notes_are_files_on_the_Drive_of_the_account()
    {
        if (TestDb.Admin() is not { } server)
        {
            return;
        }

        await using var db = await TestDb.CreateAsync(server);
        var cloud = new FakeCloud(db.ConnectionString) { Current = Anna };
        cloud.Accounts[7] = new CloudAccount(7, "anna@example.com", "Anna", false, true);
        var drive = new FakeCloudDrive(7);
        await using var app = await StartAsync(cloud, drive);
        var client = app.GetTestClient();
        var tone = await NoteAsync("Ton", "Freundlich.");
        var main = await NoteAsync("Review", $"Nutze [Ton](note:{tone}).");

        // connected without a token; from here on nobody is in the browser
        cloud.Current = null;
        await ConnectionsAsync(async c => await c.SetUpAsync(await c.HostAsync(7), null, ["Notizen"], "https://cloud.example.com/Note/Notes/View?id="));
        await UntilAsync(() => drive.Files().Count == 2);
        Assert.Equal("Nutze [Ton](Ton.md).", drive.Files()["Notizen/Review.md"]);
        Assert.All(drive.Asked, a => Assert.Equal((7L, "note"), a));

        // written on the Drive: the note has it, and says where it comes from
        var file = drive.At("Notizen/Ton.md");
        Assert.True((await drive.WriteAsync(file.Id, file.ETag!, new MemoryStream("Sachlich."u8.ToArray()), 9)).Ok);
        await UntilAsync(() => WithDb(d => d.Notes.AsNoTracking().Any(n => n.Id == tone && n.Content == "Sachlich." && n.UpdateSource == "Drive")));

        // "In MatNote öffnen" at the file leads to the note, for nobody else; "Auf dem Drive öffnen" at the note to the file
        Assert.Equal(["note.markdown"], new NoteModule().FileHandlers.Where(h => h.Opens("Ton.md")).Select(h => h.Id));
        cloud.Current = new Actor(7, false);
        var open = await client.GetAsync($"/Note/File?file=drive-{file.Id}-7");
        Assert.Equal((HttpStatusCode.Redirect, $"/Note/Notes/View?id={tone}"), (open.StatusCode, open.Headers.Location?.OriginalString));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Note/File?file=drive-{file.Id}-8")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Note/File")).StatusCode);
        var there = await client.GetAsync($"/Note/Connections?handler=File&id={main}");
        Assert.Equal((HttpStatusCode.Redirect, "/Drive/drive/view/" + drive.At("Notizen/Review.md").Id), (there.StatusCode, there.Headers.Location?.OriginalString));
        Assert.Equal("/Note/Connections", (await client.GetAsync("/Note/Connections?handler=File&id=4711")).Headers.Location?.OriginalString);

        // the Drive switched off, then broken: the connection says it, goes on later, and nothing is lost
        drive.Enabled = false;
        await ConnectionsAsync(c => c.RequestAsync(7));
        await UntilAsync(() => ProblemIs(DriveProblem.Refused));
        (drive.Enabled, drive.IsBroken) = (true, true);
        await ConnectionsAsync(c => c.RequestAsync(7));
        await UntilAsync(() => ProblemIs(DriveProblem.Unreachable));
        drive.IsBroken = false;
        await ConnectionsAsync(c => c.RequestAsync(7));
        await UntilAsync(() => ProblemIs(DriveProblem.None));
        Assert.Equal(2, drive.Files().Count);
        Assert.Equal(2, WithDb(d => d.Notes.Count()));

        // the account goes: no connection stays, the files are the Drive's
        using var scope = app.Services.CreateScope();
        await new NoteModule().DeleteDataAsync(scope.ServiceProvider, 7, CancellationToken.None);
        Assert.Equal(0, WithDb(d => d.DriveConnections.Count()));
        Assert.Equal(2, drive.Files().Count);

        async Task<long> NoteAsync(string title, string content)
            => (await (await client.PostAsJsonAsync("/api/v1/note/notes", new { title, type = "markdown", content }, Json)).Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt64();

        async Task ConnectionsAsync(Func<DriveConnectionService, Task> work)
        {
            using var s = app.Services.CreateScope();
            await work(s.ServiceProvider.GetRequiredService<DriveConnectionService>());
        }

        T WithDb<T>(Func<NoteDb, T> read)
        {
            using var s = app.Services.CreateScope();
            return read(s.ServiceProvider.GetRequiredService<NoteDb>());
        }

        bool ProblemIs(DriveProblem problem) => WithDb(d => d.DriveConnections.AsNoTracking().Any(c => !c.IsRequested && c.Problem == problem));

        static async Task UntilAsync(Func<bool> isSo, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(isSo))] string what = "")
        {
            for (var until = DateTime.UtcNow.AddSeconds(40); !isSo(); await Task.Delay(200))
            {
                Assert.True(DateTime.UtcNow < until, "never: " + what);
            }
        }
    }

    [Fact]
    public async Task The_app_switched_off_answers_404_to_the_pages()
    {
        if (TestDb.Admin() is not { } server)
        {
            return;
        }

        await using var db = await TestDb.CreateAsync(server);
        var cloud = new FakeCloud(db.ConnectionString) { Current = new Actor(7, false), Enabled = false };
        cloud.Accounts[7] = new CloudAccount(7, "anna@example.com", "Anna", false, true);
        await using var app = await StartAsync(cloud);
        Assert.Equal(HttpStatusCode.NotFound, (await app.GetTestClient().GetAsync("/Note/Notes")).StatusCode);
    }

    /// <summary>A host like MatCloud: its services, the module's services and pages (prefixed), its endpoints, its migrations; a sign-in that is the fake's actor.</summary>
    private static async Task<WebApplication> StartAsync(FakeCloud cloud, FakeCloudDrive? drive = null)
    {
        drive ??= new FakeCloudDrive(7);
        var module = new NoteModule();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ICloudAccounts>(cloud);
        builder.Services.AddSingleton<ICloudAppSwitch>(cloud);
        builder.Services.AddSingleton<IModuleShell>(cloud);
        builder.Services.AddSingleton<IModuleDatabase>(cloud);
        builder.Services.AddSingleton<IGeneralSync>(cloud);
        builder.Services.AddSingleton<IDeviceRoutes>(cloud);
        builder.Services.AddSingleton<ICloudDrives>(drive);
        builder.Services.AddSingleton<ICloudFiles>(drive);
        builder.Services.AddSingleton(cloud);
        builder.Services.AddDataProtection();
        builder.Services.AddAuthentication("fake").AddScheme<AuthenticationSchemeOptions, FakeSignIn>("fake", null);
        builder.Services.AddAuthorization();
        // MatCloud compiles the module in; a test's entry assembly is the test host, so the module's assemblies are named as parts
        builder.Services.AddRazorPages(o => module.ConfigurePages(o.Conventions))
            .AddApplicationPart(typeof(MatNoteWeb).Assembly)
            .AddApplicationPart(typeof(NoteModule).Assembly);
        module.AddServices(builder.Services);
        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        module.MapEndpoints(app);
        app.MapRazorPages();
        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<NoteDb>().Database.MigrateAsync();
        }

        await app.StartAsync();
        return app;
    }

    /// <summary>Signed in as the fake's actor (MatCloud's cookie or device token).</summary>
    private sealed class FakeSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, FakeCloud cloud)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(cloud.Current is { } actor
                ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture))], "fake")), "fake"))
                : AuthenticateResult.NoResult());
    }
}
