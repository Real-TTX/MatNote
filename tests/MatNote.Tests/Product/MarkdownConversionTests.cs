using MatNote.Data;
using MatNote.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatNote.Tests.Product;

/// <summary>
/// "Convert to Markdown" (docs/CLOUD-MODULE.md 6.4, D9): rich text becomes Markdown with its headings, lists, bold, tables and note links, the note keeps who it
/// is, the rich text stays as a version that makes the note rich text again, a folder converts with its subfolders, only the owner converts.
/// </summary>
public sealed class MarkdownConversionTests
{
    [Fact]
    public void Rich_text_becomes_Markdown_with_its_headings_lists_bold_tables_and_note_links()
    {
        var html = "<h2>Rolle</h2><p>Du bist <strong>genau</strong> und siehst <a class=\"mn-note-link\" data-note-id=\"42\" href=\"/Notes/View?id=42\">Stil [kurz]</a>.</p>"
            + "<ul><li>eins</li><li>zwei<ul><li>zwei a</li></ul></li></ul><ol><li>erst</li><li>dann</li></ol>"
            + "<table><tr><th>Feld</th><th>Wert</th></tr><tr><td>Ton</td><td>knapp</td></tr></table>"
            + "<p><a href=\"https://example.com\">Quelle</a> und <u>unten</u></p>";

        var md = MarkdownConversionService.ToMarkdown(html);

        Assert.Contains("## Rolle", md);
        Assert.Contains("Du bist **genau** und siehst [Stil (kurz)](note:42).", md);
        Assert.Contains("- eins", md);
        Assert.Contains("  - zwei a", md);
        Assert.Contains("1. erst", md);
        Assert.Contains("| Feld | Wert |", md);
        Assert.Contains("| Ton | knapp |", md);
        Assert.Contains("[Quelle](https://example.com)", md);
        Assert.Contains("<u>unten</u>", md);

        // what Markdown notes make of it again: the link to note 42, the table, the bold
        var back = MatNote.Services.Export.MarkdownService.ToHtml(md, MatNote.Services.Export.NoteDocs.Sanitizer);
        Assert.Contains("data-note-id=\"42\"", back);
        Assert.Contains("<table>", back);
        Assert.Contains("<strong>genau</strong>", back);
        Assert.Equal(string.Empty, MarkdownConversionService.ToMarkdown("<p></p>"));
    }

    [Fact]
    public async Task A_note_and_a_folder_with_its_subfolders_become_Markdown_and_the_rich_text_comes_back_from_the_history()
    {
        if (TempDatabase.Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        var host = new FakeNoteHost(db.ConnectionString);
        await using var provider = await host.ServicesAsync();
        long single, top, inSub, markdown, other, beas;
        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var notes = scope.ServiceProvider.GetRequiredService<NoteService>();
            data.People.Add(new Person { Id = 2, Username = "bea", DisplayName = "Bea" });
            var folder = new Folder { OwnerId = 1, Name = "Prompts" };
            data.Folders.Add(folder);
            await data.SaveChangesAsync();
            var sub = new Folder { OwnerId = 1, Name = "Alt", ParentId = folder.Id };
            data.Folders.Add(sub);
            await data.SaveChangesAsync();

            var target = new Note { OwnerId = 1, Type = NoteType.Markdown, Title = "Stil", Content = "knapp" };
            await notes.SaveAsync(target, null, null);
            other = target.Id;
            var note = new Note { OwnerId = 1, Type = NoteType.RichText, Title = "Allein", Content = $"<h1>Allein</h1><p>Siehe <a class=\"mn-note-link\" data-note-id=\"{other}\" href=\"/Notes/View?id={other}\">Stil</a></p>" };
            await notes.SaveAsync(note, null, "prompt");
            single = note.Id;
            var a = new Note { OwnerId = 1, Type = NoteType.RichText, Title = "Oben", FolderId = folder.Id, Content = "<ul><li>a</li></ul>" };
            var b = new Note { OwnerId = 1, Type = NoteType.RichText, Title = "Unten", FolderId = sub.Id, Content = "<p><strong>b</strong></p>" };
            var c = new Note { OwnerId = 1, Type = NoteType.Markdown, Title = "Schon", FolderId = sub.Id, Content = "# schon" };
            await notes.SaveAsync(a, null, null);
            await notes.SaveAsync(b, null, null);
            await notes.SaveAsync(c, null, null);
            top = folder.Id;
            inSub = b.Id;
            markdown = c.Id;
            var foreign = new Note { OwnerId = 2, Type = NoteType.RichText, Title = "Von Bea", Content = "<p>x</p>" };
            data.Notes.Add(foreign);
            await data.SaveChangesAsync();
            beas = foreign.Id;
        }

        // one note: Markdown with its link, its tags, the rich text as a version
        using (var scope = provider.CreateScope())
        {
            var conversion = scope.ServiceProvider.GetRequiredService<MarkdownConversionService>();
            Assert.True(await conversion.ConvertNoteAsync(single));
            Assert.False(await conversion.ConvertNoteAsync(single), "a Markdown note is not converted again");
            Assert.False(await conversion.ConvertNoteAsync(beas), "only the owner converts");
        }

        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var note = await data.Notes.Include(n => n.Tags).SingleAsync(n => n.Id == single);
            Assert.Equal(NoteType.Markdown, note.Type);
            Assert.Contains($"[Stil](note:{other})", note.Content);
            Assert.Single(note.Tags);
            Assert.True(await data.NoteLinks.AnyAsync(l => l.SourceNoteId == single && l.TargetNoteId == other), "the link to the other note is still known");
            var kept = await data.NoteVersions.SingleAsync(v => v.NoteId == single && v.Kind == VersionKind.BeforeConversion);
            Assert.Equal(NoteType.RichText, kept.Type);
            Assert.Contains("<h1>Allein</h1>", kept.Content);
            Assert.Equal(NoteType.RichText, (await data.Notes.SingleAsync(n => n.Id == beas)).Type);

            // putting the version back makes the note rich text again
            var versions = scope.ServiceProvider.GetRequiredService<NoteVersionService>();
            Assert.True(await versions.PrepareRestoreAsync(note, kept));
            await scope.ServiceProvider.GetRequiredService<NoteService>().SaveAsync(note, null, null);
        }

        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var note = await data.Notes.SingleAsync(n => n.Id == single);
            Assert.Equal(NoteType.RichText, note.Type);
            Assert.Contains("<h1>Allein</h1>", note.Content);
            Assert.Equal(NoteType.Markdown, (await data.NoteVersions.Where(v => v.NoteId == single && v.Kind == VersionKind.BeforeRestore).SingleAsync()).Type);
        }

        // a folder: its rich text notes and those of its subfolders, the Markdown note left as it was
        using (var scope = provider.CreateScope())
        {
            var conversion = scope.ServiceProvider.GetRequiredService<MarkdownConversionService>();
            Assert.Equal(2, await conversion.CountInFolderAsync(top));
            var result = await conversion.ConvertFolderAsync(top);
            Assert.Equal(new ConversionResult(2, 1), result);
            Assert.Equal(0, await conversion.CountInFolderAsync(top));
        }

        using (var scope = provider.CreateScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<NoteDb>();
            var b = await data.Notes.SingleAsync(n => n.Id == inSub);
            Assert.Equal(NoteType.Markdown, b.Type);
            Assert.Equal("**b**\n", b.Content);
            Assert.Equal("# schon", (await data.Notes.SingleAsync(n => n.Id == markdown)).Content);
        }
    }
}
