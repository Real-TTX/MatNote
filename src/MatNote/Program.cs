using System.Reflection;
using MatNote;
using MatNote.Data;
using MatNote.Hosting;
using MatNote.Localization;
using MatNote.Platform;
using MatNote.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

if (args.Contains("--healthcheck"))
{
    return await HealthCheck.RunAsync();
}

var builder = WebApplication.CreateBuilder(args);

// ---- files: one data directory (the volume), JSON for the configuration ----
var paths = new AppPaths(AppPaths.ResolveDataDir());
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(new ConfigStore<AppConfig>(paths, "app.json"));

// ---- the database (PostgreSQL) ----
var connection = Environment.GetEnvironmentVariable("MATNOTE_DB")
    ?? builder.Configuration.GetConnectionString("Default")
    ?? "Host=postgres;Port=5432;Database=matnote;Username=matnote;Password=matnote";
builder.Services.AddSingleton(new DatabaseInfo(connection));
builder.Services.AddDbContext<AppDbContext>(o => AppDbContext.Use(o, connection));

// The keys that protect the cookie and the secrets are in the volume: a session survives a restart of the container.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(paths.Keys))
    .SetApplicationName("MatNote");

builder.Services.AddMemoryCache();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddSingleton<SecretProtector>();
builder.Services.AddSingleton<PasswordService>();
builder.Services.AddSingleton<TotpService>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<LoginService>();
builder.Services.AddSingleton<SetupState>();
builder.Services.AddSingleton<MaintenanceService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MaintenanceService>());
builder.Services.AddSingleton<ShellClock>();
builder.Services.AddSingleton<Assets>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<MatNote.Services.Devices.AppDeviceService>();
builder.Services.AddBackup();

// ---- MatNote itself (MatNote.Web: its data in the schema matnote, its pages, its services) with this shell as its host ----
builder.Services.AddScoped<INoteHost, StandaloneNoteHost>();
builder.Services.AddMatNoteWeb(o =>
{
    // the notes as files on a Drive (docs/DRIVE.md): the page /Connections, a tab of the account
    o.DriveConnections = true;
    o.AccountTabs = "_AccountTabs";
    o.AppVersion = AppInfo.Version;
});

// The standalone MatNote speaks English. MATNOTE_LANGUAGE=de shows MatNote.Web's pages in German (to look at them; the shell's own pages stay English):
// the language of the product is the UI culture of the request (below), MatUi's helpers take the same language (fixed: the shell runs with invariant data).
var language = Languages.Normalize(Environment.GetEnvironmentVariable("MATNOTE_LANGUAGE"));
builder.Services.AddMatUiTexts(t => t.Language = language);

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "matnote.session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.Cookie.IsEssential = true;
        o.LoginPath = "/Account/Login";
        o.AccessDeniedPath = "/Account/AccessDenied";
        o.SlidingExpiration = true;
        o.Events.OnValidatePrincipal = SessionService.ValidateAsync;
        o.Events.OnRedirectToLogin = context =>
        {
            // a script that asks for JSON gets a status, not the sign-in page
            if (context.Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }
            else
            {
                context.Response.Redirect(context.RedirectUri);
            }

            return Task.CompletedTask;
        };
    })

    // The API for apps (MatNote's desktop app, /api/apps/v1): a bearer token of the device sign-in, only there (never for the pages).
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, MatNote.Services.Devices.AppTokenHandler>(MatNote.Services.Devices.AppTokenHandler.SchemeName, null);

// The API for apps: its sign-in 30 a minute per address, its calls 600 a minute per token.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddAppsRateLimits();
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", policy => policy.RequireRole(nameof(UserRole.Admin)));
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

builder.Services.AddRazorPages(options =>
{
    options.Conventions.AllowAnonymousToPage("/Error");
    options.Conventions.AllowAnonymousToPage("/Account/Login");
    options.Conventions.AllowAnonymousToPage("/Account/Verify");
    options.Conventions.AllowAnonymousToPage("/Account/Setup");
    options.Conventions.AllowAnonymousToPage("/Account/Register");
    options.Conventions.AllowAnonymousToPage("/Account/AccessDenied");
    options.Conventions.AuthorizeFolder("/Admin", "AdminOnly");
    options.Conventions.AddMatNotePages();
}).AddMvcOptions(o =>
{
    o.ModelBinderProviders.Insert(0, new EmptyStringBinderProvider());
    // the page models have non-nullable texts that a form may leave empty: what is required is checked by the code, with a message that says what to do
    o.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
});

// files up to the limit of the setting are accepted; the limit itself is checked where a file is read
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 600L * 1024 * 1024);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 600L * 1024 * 1024);

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // behind a reverse proxy (Caddy, nginx, Traefik) the address and the scheme of the visitor are in the headers
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

await Database.MigrateWithRetryAsync(app);

app.UseForwardedHeaders();

// MATNOTE_LANGUAGE=de (above): the UI culture of every request, so MatNote.Web's pages speak German.
if (language != Languages.Default)
{
    var culture = Languages.UiCulture(language);
    app.Use((context, next) =>
    {
        System.Globalization.CultureInfo.CurrentUICulture = culture;
        return next(context);
    });
}

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Error");
}

app.UseStatusCodePagesWithReExecute("/Error", "?code={0}");
app.UseMiddleware<SecurityHeaders>();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // files are versioned with ?v= (asp-append-version): they can be kept for a long time
        if (ctx.Context.Request.Query.ContainsKey("v"))
        {
            ctx.Context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
        }
    },
});
app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<SetupRedirect>();
app.UseMiddleware<ForcePasswordChange>();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/health", async (AppDbContext db) => await db.Database.CanConnectAsync() ? Results.Ok("ok") : Results.StatusCode(503)).AllowAnonymous();
app.MapMatNoteWeb();
app.MapAppsApi();
app.MapRazorPages();

app.Run();
return 0;

/// <summary>The build: <c>0.1.42-20261014</c> (release), <c>nightly-42-20261014</c> (development) or <c>local-20261014</c>.</summary>
public static class AppInfo
{
    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "local";
}

public partial class Program;
