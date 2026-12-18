using MatNote.Data;
using MatNote.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatNote.Tests.Product;

/// <summary>
/// A host of MatNote for the product's tests (MatDesign docs/PRODUCT-MODULES.md section 1a: the product is tested against a fake seam): one person acts, the
/// connection is a test database, the limits are small. <see cref="ServicesAsync"/> builds MatNote.Web's services on it, as a host does.
/// </summary>
internal sealed class FakeNoteHost(string connectionString) : INoteHost
{
    public static readonly NoteActor Alex = new(1, "alex", "Alex", false);

    public NoteActor? Actor { get; set; } = Alex;

    public string BasePath { get; set; } = "/";

    public string Layout => "_Layout";

    public NoteLook Look => new("system", "standard", ["/matui.css"], "/matui.boot.js", "/matui.js", string.Empty, "/favicon.svg");

    public string ConnectionString { get; } = connectionString;

    public TimeZoneInfo TimeZone => TimeZoneInfo.Utc;

    public NoteLimits Limits { get; set; } = new(5, 30);

    public string? PublicUrl => null;

    public Dictionary<string, NotePerson> Accounts { get; } = new(StringComparer.Ordinal) { ["bea"] = new NotePerson(2, "bea", "Bea") };

    public Task<NotePerson?> FindPersonAsync(string signInName, CancellationToken ct = default)
        => Task.FromResult(Accounts.GetValueOrDefault(signInName));

    /// <summary>MatNote.Web's services on this host, with its tables migrated and the acting person known.</summary>
    public async Task<ServiceProvider> ServicesAsync(Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<INoteHost>(this);
        services.AddMatNoteWeb();
        services.AddDataProtection();
        more?.Invoke(services);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<NoteDb>().Database.MigrateAsync();
        if (Actor is { } actor)
        {
            await scope.ServiceProvider.GetRequiredService<Services.PeopleService>().EnsureAsync(actor);
        }

        return provider;
    }
}
