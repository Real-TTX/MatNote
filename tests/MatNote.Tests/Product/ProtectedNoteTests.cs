using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MatNote.Data;
using MatNote.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ThixNote.Domain;

namespace MatNote.Tests.Product;

/// <summary>
/// Notes protected with a password (docs/CLOUD-MODULE.md 1.2): the server never reads one. Its form is ThixNote.Domain's (the fixtures of the package), its browser
/// code passes the same fixtures, and the rules of MatNote keep nothing readable of the text on the server (history, links, search text, attachments).
/// </summary>
public sealed class ProtectedNoteTests
{
    private static readonly JsonElement Fixtures = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Note", "encryption.json"))).RootElement;

    /// <summary>A protected file of the fixtures (iterations 1000: fast) and its text.</summary>
    private static (byte[] File, string Text, string Password) Case(int index)
    {
        var c = Fixtures.GetProperty("cases")[index];
        return (Convert.FromBase64String(c.GetProperty("file").GetString()!), c.GetProperty("text").GetString()!, c.GetProperty("password").GetString()!);
    }

    [Fact]
    public void The_form_of_a_protected_note_is_the_one_of_ThixNote_Domain()
    {
        foreach (var c in Fixtures.GetProperty("cases").EnumerateArray())
        {
            Assert.True(ProtectedNotes.IsWellFormed(Convert.FromBase64String(c.GetProperty("file").GetString()!)));
        }

        foreach (var r in Fixtures.GetProperty("refused").EnumerateArray())
        {
            var bytes = Convert.FromBase64String(r.GetProperty("file").GetString()!);
            Assert.Equal(r.GetProperty("error").GetString() == "password", ProtectedNotes.IsWellFormed(bytes));
        }

        Assert.True(ProtectedNotes.IsWellFormed(NoteEncryption.Encrypt("made by the package", NoteEncryption.CreateKey("pw"))));
        Assert.False(ProtectedNotes.IsWellFormed(Encoding.UTF8.GetBytes("# just markdown")));
        Assert.False(ProtectedNotes.IsWellFormed([]));
        Assert.False(ProtectedNotes.IsWellFormed(null));
        Assert.True(ProtectedNotes.IsProtectedFile("Tagebuch.txts", Case(0).File));
        Assert.False(ProtectedNotes.IsProtectedFile("Tagebuch.bin", Case(0).File));
    }

    /// <summary>
    /// The browser code (wwwroot/js/note-crypt-core.js) reads and writes exactly what ThixNote's C# code does: it passes the fixtures of the package, run in Node
    /// (Js/note-crypt-fixtures.cjs). Without Node on this computer the test says so and passes; in CI Node is required.
    /// </summary>
    [Fact]
    public async Task The_browser_code_passes_the_fixtures_of_ThixNote_Domain()
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Note", "encryption.json");
        var core = Path.Combine(Repo.Root, "src", "MatNote.Web", "wwwroot", "js", "note-crypt-core.js");
        var script = Path.Combine(Repo.Root, "tests", "MatNote.Tests", "Js", "note-crypt-fixtures.cjs");
        Process? node;
        try
        {
            node = Process.Start(new ProcessStartInfo("node") { ArgumentList = { script, core, fixtures }, RedirectStandardOutput = true, RedirectStandardError = true });
        }
        catch (System.ComponentModel.Win32Exception) when (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            return; // no Node here
        }

        Assert.NotNull(node);
        var output = await node.StandardOutput.ReadToEndAsync();
        var errors = await node.StandardError.ReadToEndAsync();
        await node.WaitForExitAsync();
        Assert.True(node.ExitCode == 0, $"note-crypt-core.js does not pass the fixtures of ThixNote.Domain:\n{errors}{output}");
    }

    [Fact]
    public async Task Protecting_a_note_keeps_nothing_readable_of_its_text_and_removing_it_on_purpose_gives_markdown()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var host = new FakeNoteHost(db.ConnectionString);
        await using var provider = await host.ServicesAsync();
        long id;
        using (var scope = provider.CreateScope())
        {
            var notes = scope.ServiceProvider.GetRequiredService<NoteService>();
            var other = new Note { OwnerId = 1, Type = NoteType.Markdown, Title = "Other", Content = "x" };
            await notes.SaveAsync(other, null, null);
            var note = new Note { OwnerId = 1, Type = NoteType.Markdown, Title = "Tagebuch", Content = $"Geheim [Other](note:{other.Id})" };
            await notes.SaveAsync(note, null, "privat");
            note.Content = $"Geheimer [Other](note:{other.Id})";
            await notes.SaveAsync(note, null, null);
            id = note.Id;
        }

        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            Assert.True(await data.NoteVersions.AnyAsync(v => v.NoteId == id), "the second save kept the first state");
            Assert.True(await data.NoteLinks.AnyAsync(l => l.SourceNoteId == id), "the text links to another note");
            var note = await data.Notes.SingleAsync(n => n.Id == id);
            var protectedNotes = scope.ServiceProvider.GetRequiredService<ProtectedNotes>();
            Assert.NotNull(await protectedNotes.ProtectAsync(note, Encoding.UTF8.GetBytes("not encrypted"), 1_000_000));
            Assert.Null(await protectedNotes.ProtectAsync(note, Case(1).File, 1_000_000));
        }

        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var note = await data.Notes.Include(n => n.Tags).SingleAsync(n => n.Id == id);
            Assert.Equal(NoteType.Protected, note.Type);
            Assert.Equal(string.Empty, note.Content);
            Assert.Equal(string.Empty, note.SearchText);
            Assert.Equal("Tagebuch.txts", note.FileName);
            Assert.Single(note.Tags);
            Assert.Equal(Case(1).File, await data.NoteFiles.Where(f => f.NoteId == id).Select(f => f.Data).SingleAsync());
            Assert.False(await data.NoteVersions.AnyAsync(v => v.NoteId == id), "the old plain states are gone");
            Assert.False(await data.NoteLinks.AnyAsync(l => l.SourceNoteId == id), "what the text linked to is gone");
            Assert.False(await data.Notes.AnyAsync(n => EF.Functions.ILike(n.SearchText, "%geheim%")), "the search never finds its text");

            // a new state from the browser: well-formed only
            var protectedNotes = scope.ServiceProvider.GetRequiredService<ProtectedNotes>();
            Assert.NotNull(await protectedNotes.SaveAsync(note, [1, 2, 3], 1_000_000));
            Assert.NotNull(await protectedNotes.SaveAsync(note, Case(0).File, 10));
            Assert.Null(await protectedNotes.SaveAsync(note, Case(0).File, 1_000_000));

            // no attachments while it is protected
            var attachments = scope.ServiceProvider.GetRequiredService<AttachmentService>();
            var (added, error) = await attachments.AddAsync(id, Upload("a.txt", "plain"));
            Assert.Null(added);
            Assert.Contains("not be encrypted", error);

            // the title stays readable and renames the file
            note.Title = "Tagebuch 2027";
            await scope.ServiceProvider.GetRequiredService<NoteService>().SaveAsync(note, null, null);
            Assert.Equal("Tagebuch 2027.txts", note.FileName);
            Assert.Equal(string.Empty, note.SearchText);
        }

        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var note = await data.Notes.SingleAsync(n => n.Id == id);
            Assert.Null(await scope.ServiceProvider.GetRequiredService<ProtectedNotes>().UnprotectAsync(note, Case(0).Text));
        }

        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var note = await data.Notes.SingleAsync(n => n.Id == id);
            Assert.Equal(NoteType.Markdown, note.Type);
            Assert.Equal(Case(0).Text, note.Content);
            Assert.Null(note.FileName);
            Assert.False(await data.NoteFiles.AnyAsync(f => f.NoteId == id), "the encrypted file is gone");
            Assert.False(await data.NoteVersions.AnyAsync(v => v.NoteId == id), "an empty 'state before' of the protected note is not kept");
        }
    }

    [Fact]
    public async Task Only_markdown_and_plain_text_without_attachments_are_protected_and_a_txts_file_stays_protected()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var host = new FakeNoteHost(db.ConnectionString);
        await using var provider = await host.ServicesAsync();
        using var scope = provider.CreateScope();
        var notes = scope.ServiceProvider.GetRequiredService<NoteService>();
        var protectedNotes = scope.ServiceProvider.GetRequiredService<ProtectedNotes>();

        var rich = new Note { OwnerId = 1, Type = NoteType.RichText, Title = "Rich", Content = "<p>x</p>" };
        await notes.SaveAsync(rich, null, null);
        Assert.Contains("Markdown or plain text", await protectedNotes.ProtectAsync(rich, Case(0).File, 1_000_000));

        var plain = new Note { OwnerId = 1, Type = NoteType.PlainText, Title = "Plain", Content = "x" };
        await notes.SaveAsync(plain, null, null);
        await scope.ServiceProvider.GetRequiredService<AttachmentService>().AddAsync(plain.Id, Upload("a.txt", "x"));
        Assert.Contains("attached files", await protectedNotes.ProtectAsync(plain, Case(0).File, 1_000_000));

        // an upload, an import or a copy of a .txts of ThixNote is a protected note; a .txts that is not encrypted is an ordinary file
        var uploaded = new Note { OwnerId = 1, Title = "Upload" };
        await notes.SaveAsync(uploaded, Upload("Tagebuch.txts", Case(2).File), null);
        Assert.Equal(NoteType.Protected, uploaded.Type);
        Assert.Equal(string.Empty, uploaded.SearchText);
        var fake = new Note { OwnerId = 1, Title = "Fake" };
        await notes.SaveAsync(fake, Upload("Fake.txts", "plain text"), null);
        Assert.Equal(NoteType.File, fake.Type);

        var copy = await scope.ServiceProvider.GetRequiredService<DuplicateService>().DuplicateNoteAsync(uploaded.Id, 1);
        var copied = await scope.ServiceProvider.GetRequiredService<NoteDb>().Notes.SingleAsync(n => n.Id == copy!.Id);
        Assert.Equal(NoteType.Protected, copied.Type);
    }

    private static FormFile Upload(string name, string text) => Upload(name, Encoding.UTF8.GetBytes(text));

    private static FormFile Upload(string name, byte[] data)
        => new(new MemoryStream(data), 0, data.Length, "files", name) { Headers = new HeaderDictionary(), ContentType = "application/octet-stream" };
}
