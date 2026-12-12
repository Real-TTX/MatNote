using System.Text.Json;
using MatNote.Data;
using MatNote.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ThixNote.Domain;

namespace MatNote.Tests.Product;

/// <summary>
/// The move of MatCloud's note items into MatNote (docs/CLOUD-MODULE.md 1.4, the product side), against a throwaway PostgreSQL: the items are written with ThixNote.Domain
/// (as ThixNote and MatCloud write them), the folders, notes, protected notes and old keys come out as the design says, once.
/// </summary>
public sealed class NoteImportTests
{
    private static readonly DateTime Monday = new(2026, 12, 7, 9, 30, 0, DateTimeKind.Utc);

    private static NoteImportItem Item(string key, NoteData data, int days = 0) => new(key, NoteItems.Serialize(data), Monday.AddDays(days));

    [Fact]
    public async Task The_items_of_the_general_sync_become_folders_notes_and_protected_notes_of_the_person_once()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var host = new FakeNoteHost(db.ConnectionString);
        await using var provider = await host.ServicesAsync();
        var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Note", "encryption.json"))).RootElement.GetProperty("cases")[0];
        var protectedFile = fixture.GetProperty("file").GetString()!;

        var folders = new[]
        {
            new NoteImportItem("Arbeit", "{}", Monday),
            new NoteImportItem("Arbeit/Projekte/Leer", "{}", Monday),
            new NoteImportItem("Weg", "{}", Monday, IsDeleted: true),
        };
        var notes = new[]
        {
            Item("k1", new NoteData("Arbeit/Projekte/Plan.md", "# Plan\n\nÄpfel und Birnen"), 1),
            Item("k2", new NoteData("Einkauf.txt", "Milch")),
            Item("k3", new NoteData("Privat/Tagebuch.txts", null, protectedFile), 2),
            Item("k4", new NoteData("Arbeit/Plan (Konflikt ANNA-PC).md", "alt", null, Unprotected: true)),
            Item("k5", new NoteData("Kaputt.txts", null, Convert.ToBase64String("kein QNSEC1"u8.ToArray()))),
            new NoteImportItem("k6", "not json", Monday),
            Item("k7", new NoteData("Beides.md", "x", protectedFile)),
            new NoteImportItem("k8", null, Monday, IsDeleted: true),
        };

        NoteImportResult result;
        using (var scope = provider.CreateScope())
        {
            result = await scope.ServiceProvider.GetRequiredService<NoteImportService>().ImportAsync(1, NoteImportService.MatCloudNote, folders, notes);
        }

        Assert.True(result.Ran);
        Assert.Equal(4, result.Notes);
        Assert.Equal(1, result.Protected);
        Assert.Equal(3, result.Skipped);
        Assert.Equal(4, result.Folders); // Arbeit, Arbeit/Projekte, Arbeit/Projekte/Leer, Privat – the tombstone "Weg" is not taken

        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var all = await data.Folders.AsNoTracking().ToListAsync();
            string PathOf(long? id) => id is { } x && all.Single(f => f.Id == x) is var f ? (f.ParentId is null ? f.Name : PathOf(f.ParentId) + "/" + f.Name) : string.Empty;
            Assert.Equal(["Arbeit", "Arbeit/Projekte", "Arbeit/Projekte/Leer", "Privat"], all.Select(f => PathOf(f.Id)).Order(StringComparer.Ordinal));
            Assert.All(all, f => Assert.Equal(1, f.OwnerId));

            var plan = await data.Notes.AsNoTracking().SingleAsync(n => n.Title == "Plan");
            Assert.Equal(NoteType.Markdown, plan.Type);
            Assert.Equal("Arbeit/Projekte", PathOf(plan.FolderId));
            Assert.Contains("Äpfel", plan.SearchText);
            Assert.Equal(Monday.AddDays(1), plan.UpdateDate);
            Assert.Equal(Monday.AddDays(1), plan.CreateDate);

            var shopping = await data.Notes.AsNoTracking().SingleAsync(n => n.Title == "Einkauf");
            Assert.Equal(NoteType.PlainText, shopping.Type);
            Assert.Null(shopping.FolderId);

            var diary = await data.Notes.AsNoTracking().SingleAsync(n => n.Title == "Tagebuch");
            Assert.Equal(NoteType.Protected, diary.Type);
            Assert.Equal(string.Empty, diary.SearchText);
            Assert.Equal(Convert.FromBase64String(protectedFile), await data.NoteFiles.Where(f => f.NoteId == diary.Id).Select(f => f.Data).SingleAsync());
            Assert.Equal("Tagebuch.txts", diary.FileName);

            Assert.True(await data.Notes.AnyAsync(n => n.Title == "Plan (Konflikt ANNA-PC)"), "a conflict copy is a note like every other");

            var keys = await scope.ServiceProvider.GetRequiredService<NoteImportService>().LegacyIdsAsync(1);
            Assert.Contains(keys, k => k.Kind == "note" && k.OldKey == "k1" && k.NewId == plan.Id);
            Assert.Contains(keys, k => k.Kind == "folder" && k.OldKey == "Arbeit/Projekte/Leer");
            Assert.DoesNotContain(keys, k => k.OldKey is "k5" or "k6" or "k7" or "k8" or "Weg");
        }

        // once: a second run takes nothing and answers the counts of the first
        using (var scope = provider.CreateScope())
        {
            var again = await scope.ServiceProvider.GetRequiredService<NoteImportService>().ImportAsync(1, NoteImportService.MatCloudNote, folders, notes);
            Assert.False(again.Ran);
            Assert.Equal(4, again.Notes);
            Assert.Equal(4, await scope.ServiceProvider.GetRequiredService<NoteDb>().Notes.CountAsync());
        }
    }

    [Fact]
    public async Task Long_names_are_cut_and_deep_folders_merged_never_thrown()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var host = new FakeNoteHost(db.ConnectionString);
        await using var provider = await host.ServicesAsync();
        using var scope = provider.CreateScope();
        var deep = string.Join('/', Enumerable.Range(1, FolderService.MaxDepth + 3).Select(i => "Ebene" + i));
        var result = await scope.ServiceProvider.GetRequiredService<NoteImportService>().ImportAsync(1, "test",
            [new NoteImportItem(new string('O', 130), "{}", Monday)],
            [Item("n1", new NoteData(deep + "/Tief.md", "x")), Item("n2", new NoteData(new string('T', 300) + ".md", "y"))]);
        Assert.Equal(2, result.Notes);
        Assert.Equal(3, result.Cut);
        var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
        Assert.Equal(120, (await data.Folders.SingleAsync(f => f.Name.StartsWith("OOO"))).Name.Length);
        Assert.Equal(NoteService.MaxTitleLength, (await data.Notes.SingleAsync(n => n.Title.StartsWith("TTT"))).Title.Length);
        Assert.Equal(FolderService.MaxDepth + 1, await data.Folders.CountAsync());
    }
}
