using System.IO.Compression;
using System.Text;
using MatNote.Data;
using MatNote.Services;
using MatNote.Services.Export;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatNote.Tests.Product;

/// <summary>Notes that link to each other by the paths of their files (docs/DRIVE.md section 4) become notes that link by id, against a throwaway PostgreSQL.</summary>
public sealed class LinkedFilesTests
{
    private static MemoryStream Zip(params (string Name, string Text)[] files)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
        }

        memory.Position = 0;
        return memory;
    }

    [Fact]
    public async Task A_zip_of_files_that_link_to_each_other_becomes_linked_notes()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        await using var provider = await new FakeNoteHost(db.ConnectionString).ServicesAsync();
        using var scope = provider.CreateScope();
        var plan = FolderArchive.Read(Zip(
            ("Prompts/Code review.md", "Use the [Tone](Building%20blocks/Tone.md), see [web](https://example.com) and [nothing](Nowhere.md)."),
            ("Prompts/Building blocks/Tone.md", "[back](../Code%20review.md)"),
            ("Prompts/Page.html", "<p><a href=\"Building%20blocks/Tone.md\">Tone</a></p>")), 1_000_000, "x");
        var result = await scope.ServiceProvider.GetRequiredService<FolderImporter>().ImportAsync(plan, 1, null);
        Assert.Equal((3, 0), (result.Notes, result.Skipped.Count));

        var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
        var notes = await data.Notes.AsNoTracking().ToDictionaryAsync(n => n.Title);
        Assert.Equal($"Use the [Tone](note:{notes["Tone"].Id}), see [web](https://example.com) and [nothing](Nowhere.md).", notes["Code review"].Content);
        Assert.Equal($"[back](note:{notes["Code review"].Id})", notes["Tone"].Content);
        Assert.Contains($"data-note-id=\"{notes["Tone"].Id}\"", notes["Page"].Content);
        Assert.Equal(3, await data.NoteLinks.CountAsync()); // the backlinks know them too
    }

    [Fact]
    public async Task A_folder_that_is_copied_or_exported_and_imported_links_its_own_notes()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        await using var provider = await new FakeNoteHost(db.ConnectionString).ServicesAsync();
        using var scope = provider.CreateScope();
        var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
        var notes = scope.ServiceProvider.GetRequiredService<NoteService>();
        var folder = new Folder { OwnerId = 1, Name = "Prompts" };
        data.Folders.Add(folder);
        await data.SaveChangesAsync();

        async Task<Note> AddAsync(string title, NoteType type, long? folderId, string content)
        {
            var note = new Note { OwnerId = 1, CreateUserId = 1, Title = title, Type = type, FolderId = folderId, Content = content };
            await notes.SaveAsync(note, null, null);
            return note;
        }

        var outside = await AddAsync("Outside", NoteType.Markdown, null, "x");
        var tone = await AddAsync("Tone", NoteType.Markdown, folder.Id, "kind");
        await AddAsync("Tone", NoteType.Markdown, folder.Id, $"[first](note:{tone.Id})"); // the same title twice
        await AddAsync("Rich", NoteType.RichText, folder.Id, "<p>" + Export.Kit.Link(tone.Id, "Tone") + "</p>");
        await AddAsync("Main", NoteType.Markdown, folder.Id, $"[Tone](note:{tone.Id}) [Out](note:{outside.Id})");
        data.ChangeTracker.Clear();

        // the copy of a folder: links inside point at the copies, a link out of it stays
        var copyId = await scope.ServiceProvider.GetRequiredService<DuplicateService>().DuplicateFolderAsync(folder.Id, 1);
        var copy = await data.Notes.AsNoTracking().Where(n => n.FolderId == copyId).ToListAsync();
        Assert.Equal(4, copy.Count);
        var copiedTone = copy.Single(n => n.Content == "kind");
        Assert.Equal($"[Tone](note:{copiedTone.Id}) [Out](note:{outside.Id})", copy.Single(n => n.Title == "Main").Content);
        Assert.Equal($"[first](note:{copiedTone.Id})", copy.Single(n => n.Title == "Tone" && n.Id != copiedTone.Id).Content);
        Assert.Contains($"data-note-id=\"{copiedTone.Id}\"", copy.Single(n => n.Title == "Rich").Content);

        // an archive: the link out of it loses its target, as before
        data.ChangeTracker.Clear();
        var inside = await data.Notes.AsNoTracking().Where(n => n.FolderId == folder.Id).ToListAsync();
        var archive = await FolderArchive.WriteAsync("Prompts", folder.Id, [new(folder.Id, null, "Prompts", null)], inside, scope.ServiceProvider.GetRequiredService<INoteFileStore>(), 1);
        var result = await scope.ServiceProvider.GetRequiredService<FolderImporter>().ImportAsync(FolderArchive.Read(new MemoryStream(archive.Data), 1_000_000, "x"), 1, null);
        var imported = await data.Notes.AsNoTracking().Where(n => n.FolderId == result.OpenFolderId).ToListAsync();
        var importedTone = imported.Single(n => n.Content == "kind");
        Assert.Equal($"[Tone](note:{importedTone.Id}) Out", imported.Single(n => n.Title == "Main").Content);
        Assert.DoesNotContain(imported, n => n.Content.Contains(".md", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_archive_of_before_still_brings_its_links_by_id()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        await using var provider = await new FakeNoteHost(db.ConnectionString).ServicesAsync();
        using var scope = provider.CreateScope();
        const string manifest = """
            {"app":"MatNotes","format":"folder","version":1,"name":"Old","root":7,"folders":[{"id":7,"parentId":null,"name":"Old","color":null}],
             "notes":[{"id":500,"folderId":7,"title":"A","type":"Markdown","favorite":false,"tags":[],"path":"A.md","attachments":[]},
                      {"id":501,"folderId":7,"title":"B","type":"Markdown","favorite":false,"tags":[],"path":"B.md","attachments":[]}]}
            """;
        var plan = FolderArchive.Read(Zip((FolderArchive.ManifestName, manifest), ("A.md", "[B](note:501) [gone](note:77)"), ("B.md", "b")), 1_000_000, "x");
        await scope.ServiceProvider.GetRequiredService<FolderImporter>().ImportAsync(plan, 1, null);
        var notes = await scope.ServiceProvider.GetRequiredService<NoteDb>().Notes.AsNoTracking().ToDictionaryAsync(n => n.Title);
        Assert.Equal($"[B](note:{notes["B"].Id}) gone", notes["A"].Content);
    }
}
