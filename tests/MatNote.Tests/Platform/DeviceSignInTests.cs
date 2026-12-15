using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MatNote.Data;
using MatNote.Services;
using MatNote.Services.Devices;
using MatNote.Tests.Product;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace MatNote.Tests.Platform;

/// <summary>
/// The standalone MatNote as a server of MatNote's desktop app (docs/CLOUD-MODULE.md 6.1): the whole shell on a throwaway PostgreSQL, a device signs in with a code
/// the person allows, calls MatNote's API for apps with its token as the person (and as the device: MatNote keeps where a note was written), and stops at once when
/// it is disconnected. Needs <c>MATNOTE_TEST_DB</c> (CI has it); its user is called <c>matnote</c> there, as in the stacks, so the new tables must say their schema.
/// </summary>
[Collection(ShellCollection.Name)]
public sealed class DeviceSignInTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task A_device_signs_in_with_a_code_the_person_allows_calls_the_api_as_the_person_and_stops_when_disconnected()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        await using var shell = new Shell(db.ConnectionString);
        var client = shell.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var anna = await shell.UserAsync("anna", "Anna");

        // the device asks for a code; the address it opens is the page that allows it
        var start = await Post(client, "/api/apps/v1/device/start", new { client = AppDeviceService.DesktopClient, deviceName = "ANNA-PC" });
        Assert.Equal(HttpStatusCode.OK, start.Status);
        var deviceCode = start.Body.GetProperty("deviceCode").GetString()!;
        var userCode = start.Body.GetProperty("userCode").GetString()!;
        Assert.Matches("^[A-Z]{4}-[0-9]{4}$", userCode);
        Assert.EndsWith($"/Account/Apps/Link?code={userCode}", start.Body.GetProperty("verificationUrl").GetString());
        Assert.Equal(AppDeviceService.Interval, start.Body.GetProperty("interval").GetInt32());

        // nobody allowed it yet
        var pending = await Post(client, "/api/apps/v1/device/poll", new { deviceCode });
        Assert.Equal((HttpStatusCode)428, pending.Status);
        Assert.Equal("authorization_pending", pending.Body.GetProperty("error").GetString());

        // without a token the API answers 401 with JSON (never the sign-in page)
        var anonymous = await client.GetAsync("/api/apps/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("unauthorized", (await anonymous.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("error").GetString());

        // the person allows the code (lower case and without the dash works too) – the token comes once
        Assert.NotNull(await shell.DecideAsync(anna, userCode.Replace("-", string.Empty).ToLowerInvariant(), allow: true));
        var granted = await Post(client, "/api/apps/v1/device/poll", new { deviceCode });
        Assert.Equal(HttpStatusCode.OK, granted.Status);
        var token = granted.Body.GetProperty("token").GetString()!;
        Assert.StartsWith(AppDeviceService.TokenPrefix, token);
        Assert.Equal("Anna", granted.Body.GetProperty("accountName").GetString());
        var again = await Post(client, "/api/apps/v1/device/poll", new { deviceCode });
        Assert.Equal("expired_token", again.Body.GetProperty("error").GetString());

        // the API as Anna, from ANNA-PC
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/me", Json);
        Assert.Equal(anna, me.GetProperty("person").GetProperty("id").GetInt64());
        Assert.Equal("Anna", me.GetProperty("person").GetProperty("name").GetString());
        var note = await Post(client, "/api/apps/v1/notes", new { title = "Prompt", type = "markdown", content = "# Prompt" });
        Assert.Equal(HttpStatusCode.Created, note.Status);
        Assert.Equal("ANNA-PC", note.Body.GetProperty("source").GetString());
        var feed = await client.GetFromJsonAsync<JsonElement>("/api/apps/v1/changes", Json);
        Assert.Single(feed.GetProperty("notes").EnumerateArray());

        // the device is listed for Anna, kept only as a hash, in the schema public
        var device = Assert.Single(await shell.DevicesAsync(anna));
        Assert.Equal("ANNA-PC", device.DeviceName);
        Assert.NotNull(device.LastUsedDate);
        Assert.Equal("public", await shell.SchemaOfAsync("AppDevice"));
        Assert.Equal("public", await shell.SchemaOfAsync("AppDeviceCode"));
        Assert.False(await shell.AnyTokenStoredAsync(token));

        // the cookie of a browser is no way into the API for apps, and a token no way into the pages
        var page = await client.GetAsync("/Notes");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);

        // disconnected: the token stops at once
        Assert.Equal("ANNA-PC", await shell.RevokeAsync(anna, device.Id));
        var gone = await client.GetAsync("/api/apps/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, gone.StatusCode);
    }

    [Fact]
    public async Task A_denied_code_gives_no_token_and_a_switched_off_account_none_either()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        await using var shell = new Shell(db.ConnectionString);
        var client = shell.CreateClient();
        var anna = await shell.UserAsync("anna", "Anna");

        var denied = await Post(client, "/api/apps/v1/device/start", new { client = AppDeviceService.DesktopClient, deviceName = "WORK-PC" });
        await shell.DecideAsync(anna, denied.Body.GetProperty("userCode").GetString()!, allow: false);
        var poll = await Post(client, "/api/apps/v1/device/poll", new { deviceCode = denied.Body.GetProperty("deviceCode").GetString() });
        Assert.Equal(HttpStatusCode.BadRequest, poll.Status);
        Assert.Equal("access_denied", poll.Body.GetProperty("error").GetString());

        // a code that is decided cannot be decided again; an unknown code is nothing
        Assert.Null(await shell.DecideAsync(anna, denied.Body.GetProperty("userCode").GetString()!, allow: true));
        Assert.Null(await shell.DecideAsync(anna, "ABCD-0000", allow: true));

        // allowed, but the account is switched off before the device fetches its token
        var late = await Post(client, "/api/apps/v1/device/start", new { client = AppDeviceService.DesktopClient, deviceName = "ANNA-PC" });
        await shell.DecideAsync(anna, late.Body.GetProperty("userCode").GetString()!, allow: true);
        await shell.SwitchOffAsync(anna);
        var none = await Post(client, "/api/apps/v1/device/poll", new { deviceCode = late.Body.GetProperty("deviceCode").GetString() });
        Assert.Equal("expired_token", none.Body.GetProperty("error").GetString());

        // a body that is no JSON object
        var bad = await client.PostAsync("/api/apps/v1/device/start", new StringContent("nonsense", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Post(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body, Json);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Json));
    }

    /// <summary>The whole standalone shell (<c>Program</c>) on one database, with a data folder of its own.</summary>
    private sealed class Shell : WebApplicationFactory<Program>
    {
        private readonly string _data = Path.Combine(Path.GetTempPath(), "mn-shell-" + Guid.NewGuid().ToString("N")[..8]);

        public Shell(string connection)
        {
            // the shell reads both at its start (the collection keeps the tests that set them apart)
            Directory.CreateDirectory(_data);
            Environment.SetEnvironmentVariable("MATNOTE_DB", connection);
            Environment.SetEnvironmentVariable("MATNOTE_DATA", _data);
        }

        public async Task<long> UserAsync(string username, string name)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = scope.ServiceProvider.GetRequiredService<UserService>().Create(username, name, null, "Start12345", UserRole.Admin);
            await db.SaveChangesAsync();
            return user.Id;
        }

        public async Task<DeviceRequest?> DecideAsync(long userId, string code, bool allow)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDeviceService>().DecideAsync(userId, code, allow);
        }

        public async Task<List<ConnectedApp>> DevicesAsync(long userId)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDeviceService>().ListAsync(userId);
        }

        public async Task<string?> RevokeAsync(long userId, long id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDeviceService>().RevokeAsync(userId, id);
        }

        public async Task SwitchOffAsync(long userId)
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
            SessionService.Invalidate();
        }

        public async Task<bool> AnyTokenStoredAsync(string token)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppDevices.AnyAsync(d => d.TokenHash == token);
        }

        public async Task<string?> SchemaOfAsync(string table)
        {
            using var scope = Services.CreateScope();
            var connection = scope.ServiceProvider.GetRequiredService<DatabaseInfo>().ConnectionString;
            await using var c = new NpgsqlConnection(connection);
            await c.OpenAsync();
            await using var cmd = new NpgsqlCommand("select table_schema from information_schema.tables where table_name = @t", c);
            cmd.Parameters.AddWithValue("t", table);
            return await cmd.ExecuteScalarAsync() as string;
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            NpgsqlConnection.ClearAllPools();
            try
            {
                Directory.Delete(_data, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>The tests that start the whole shell: one at a time (the shell reads its database and data folder from the environment).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ShellCollection
{
    public const string Name = "Shell";
}
