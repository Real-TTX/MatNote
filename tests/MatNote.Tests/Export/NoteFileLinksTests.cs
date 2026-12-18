using System.IO.Compression;
using System.Text;
using MatNote.Data;
using MatNote.Services;
using MatNote.Services.Export;

namespace MatNote.Tests.Export;

/// <summary>Notes as files (docs/DRIVE.md sections 3 and 4): where each note lies, and the links between them as relative paths, there and back.</summary>
public class NoteFileLinksTests
{
    private static readonly ArchiveFolder[] Folders =
    [
        new(1, null, "Prompts", null),
        new(2, 1, "Building blocks", null),
        new(3, null, "Übung (alt) #1 50%", null),
    ];

    private static readonly NoteFileTree Tree = NoteFileTree.Build(Folders, null,
    [
        new(10, 1, "Code review.md"),
        new(11, 2, "Tone.md"),
        new(12, null, "Ideas.txt"),
        new(13, 3, "Grüße & [Küsse] {{name}} `x`.md"),
        new(14, 2, "Tone.md"),
        new(15, null, "Page.html"),
    ]);

    private static string Out(string text, long from = 10, NoteType type = NoteType.Markdown) => NoteFileLinks.ToFile(type, text, Tree.PathOf(from)!, Tree.PathOf);

    private static string In(string text, long to = 10, NoteType type = NoteType.Markdown) => NoteFileLinks.ToNote(type, text, Tree.PathOf(to)!, Tree.NoteAt);

    // ------------------------------------------------------------------------------------------------------------------------ the tree

    [Fact]
    public void Every_note_lies_in_the_directory_of_its_folder_and_a_taken_name_gets_a_number()
    {
        Assert.Equal("Prompts/Code review.md", Tree.PathOf(10));
        Assert.Equal("Prompts/Building blocks/Tone.md", Tree.PathOf(11));
        Assert.Equal("Prompts/Building blocks/Tone (2).md", Tree.PathOf(14));
        Assert.Equal("Ideas.txt", Tree.PathOf(12));
        Assert.Null(Tree.PathOf(99));
        Assert.Equal(11, Tree.NoteAt("prompts/building BLOCKS/tone.md"));
        Assert.Null(Tree.NoteAt("Prompts/Tone.md"));
    }

    [Fact]
    public void Two_folders_with_one_safe_name_are_two_directories_and_the_root_has_none()
    {
        var tree = NoteFileTree.Build([new(1, 77, "Root", null), new(2, 1, "A/B", null), new(3, 1, "A:B", null), new(4, 3, "v1.2", null), new(5, 3, "V1.2", null), new(6, 88, "Lost", null)], 1,
            [new(20, 2, "x.md"), new(21, 3, "x.md"), new(22, 1, "x.md"), new(23, 5, "x.md"), new(24, 6, "x.md"), new(25, 404, "y.md")]);
        Assert.Equal("A B/x.md", tree.PathOf(20));
        Assert.Equal("A B (2)/x.md", tree.PathOf(21));
        Assert.Equal("x.md", tree.PathOf(22));
        Assert.Equal("A B (2)/V1.2 (2)/x.md", tree.PathOf(23));
        Assert.Equal("Lost/x.md", tree.PathOf(24));
        Assert.Equal("y.md", tree.PathOf(25));
    }

    [Fact]
    public void Folders_that_are_each_others_parent_do_not_hang_and_long_names_stay_apart()
    {
        var name = new string('n', 130);
        var tree = NoteFileTree.Build([new(1, 2, "a", null), new(2, 1, "b", null), new(3, null, name, null), new(4, null, name, null)], null, [new(20, 1, "x.md"), new(21, 3, "x.md"), new(22, 4, "x.md")]);
        Assert.Equal("x.md", tree.PathOf(20));
        Assert.NotEqual(tree.PathOf(21), tree.PathOf(22));
        Assert.Equal(22, tree.NoteAt(tree.PathOf(22)!));
    }

    [Theory]
    [InlineData("CON", "CON_")]
    [InlineData("con.notes.md", "con_.notes.md")]
    [InlineData("Concept.md", "Concept.md")]
    [InlineData("A/B: C?.md", "A B C.md")]
    public void A_name_is_one_every_file_system_takes(string name, string safe) => Assert.Equal(safe, FileNames.Safe(name));

    [Fact]
    public void An_umlaut_of_macOS_is_the_same_letter() => Assert.Equal(13, Tree.NoteAt(Tree.PathOf(13)!.Normalize(NormalizationForm.FormD)));

    // ------------------------------------------------------------------------------------------------------------------------ there and back

    [Theory]
    [InlineData(10, 11, "Building%20blocks/Tone.md")]
    [InlineData(11, 10, "../Code%20review.md")]
    [InlineData(11, 14, "Tone%20%282%29.md")]
    [InlineData(11, 12, "../../Ideas.txt")]
    [InlineData(12, 13, "Übung%20%28alt%29%20%231%2050%25/Grüße%20%26%20%5BKüsse%5D%20%7B%7Bname%7D%7D%20%60x%60.md")]
    [InlineData(10, 10, "Code%20review.md")]
    public void A_link_is_the_path_from_the_directory_of_its_file(long from, long to, string path)
    {
        var text = $"See [it](note:{to}).";
        Assert.Equal($"See [it]({path}).", Out(text, from));
        Assert.Equal(text, In(Out(text, from), from));
    }

    [Theory]
    [InlineData("# [a](note:11)\n\n- one [b](note:12), [c](note:13)\n  - two **[d](note:14)**\n\n> [e](note:10)\n\n| x | y |\n|---|---|\n| [f](note:11) | [g *h*](note:12) |\n")]
    [InlineData("line\r\n[a](note:11)\r\n\r\n1. [b](note:12)\r\n")]
    [InlineData("[a](note:11 \"a hint\") and [b](<note:12>)")]
    [InlineData("🙂 ä [a](note:11)\t[b](note:11)")]
    [InlineData("[not here](note:99) [a [b] c](note:11) \\[no](note:11)")]
    [InlineData("{{topic|x}} [{{topic}}](note:11)")]
    [InlineData("no links at all ](")]
    public void What_goes_out_comes_back_exactly(string text)
    {
        var file = Out(text);
        Assert.Equal(text.Replace("<note:12>", "note:12"), In(file));
        Assert.Equal(file, Out(In(file)));
    }

    [Fact]
    public void Code_pictures_and_notes_without_a_file_stay()
    {
        const string text = "`[a](note:11)`\n\n```\n[b](note:11)\n```\n\n    [c](note:11)\n\n![d](note:11) [e](note:99)\n";
        Assert.Equal(text, Out(text));
        Assert.Equal("[e](https://notes.example/Notes/View?id=99)", NoteFileLinks.ToFile(NoteType.Markdown, "[e](note:99)", "a.md", Tree.PathOf, id => "https://notes.example/Notes/View?id=" + id));
    }

    [Theory]
    [InlineData("[a](./Building%20blocks/Tone.md)", "[a](note:11)")]
    [InlineData("[a](<Building blocks/Tone.md>)", "[a](note:11)")]
    [InlineData("[a](Building%20blocks%5CTone.md)", "[a](Building%20blocks%5CTone.md)")]
    [InlineData("[a](building%20blocks/TONE)", "[a](note:11)")]
    [InlineData("[a](../Ideas.txt)", "[a](note:12)")]
    [InlineData("[a](../%C3%9Cbung%20%28alt%29%20%231%2050%25/Gr%C3%BC%C3%9Fe%20%26%20%5BK%C3%BCsse%5D%20%7B%7Bname%7D%7D%20%60x%60.md)", "[a](note:13)")]
    public void A_path_as_another_program_writes_it_is_understood(string file, string note) => Assert.Equal(note, In(file));

    [Theory]
    [InlineData("[a](https://example.com/Tone.md)")]
    [InlineData("[a](mailto:a@b.c)")]
    [InlineData("[a](/Building%20blocks/Tone.md)")]
    [InlineData("[a](../../../Ideas.txt)")]
    [InlineData("[a](Building%20blocks/Tone.md#part)")]
    [InlineData("[a](Nowhere.md)")]
    [InlineData("[a](#part) [b]() [c](javascript:x)")]
    [InlineData("![a](Building%20blocks/Tone.md)")]
    [InlineData("`[a](Building%20blocks/Tone.md)`")]
    [InlineData("<https://example.com> https://example.com/Tone.md")]
    public void Every_other_link_stays_exactly_as_it_was_written(string file) => Assert.Equal(file, In(file));

    [Fact]
    public void An_address_of_this_MatNote_names_the_note()
    {
        static long? Mine(string url) => url.StartsWith("https://notes.example/Notes/View?id=", StringComparison.Ordinal) ? long.Parse(url["https://notes.example/Notes/View?id=".Length..]) : null;
        Assert.Equal("[a](note:99) [b](https://other.example/Notes/View?id=5)",
            NoteFileLinks.ToNote(NoteType.Markdown, "[a](https://notes.example/Notes/View?id=99) [b](https://other.example/Notes/View?id=5)", "x.md", Tree.NoteAt, Mine));
    }

    [Fact]
    public void Plain_text_and_web_pages_link_the_same_way()
    {
        const string plain = "see [Tone](note:11)\nand [gone](note:99)";
        Assert.Equal("see [Tone](Prompts/Building%20blocks/Tone.md)\nand [gone](note:99)", Out(plain, 12, NoteType.PlainText));
        Assert.Equal(plain, In(Out(plain, 12, NoteType.PlainText), 12, NoteType.PlainText));

        var rich = Out("<p>" + Kit.Link(11, "Tone") + "</p>", 15, NoteType.RichText);
        Assert.Contains("href=\"Prompts/Building%20blocks/Tone.md\"", rich);
        Assert.Contains("data-note-id=\"11\"", rich);
        var back = In("<p><a href=\"Prompts/Building%20blocks/Tone.md\">Tone</a> <a href=\"https://x.y\">x</a></p>", 15, NoteType.RichText);
        Assert.Contains("data-note-id=\"11\"", back);
        Assert.Contains("href=\"/Notes/View?id=11\"", back);
        Assert.Contains("<a href=\"https://x.y\">x</a>", back);
    }

    /// <summary>Many texts and trees made by chance (always the same ones): out and back gives the same text, and the file does not change any more.</summary>
    [Fact]
    public void Every_made_up_text_comes_back_exactly()
    {
        var random = new Random(42);
        string Pick(params string[] from) => from[random.Next(from.Length)];
        string Name() => string.Concat(Enumerable.Range(0, random.Next(1, 5)).Select(_ => Pick("Plan", "plan", " ", "ä", "(", ")", "#", "%", "%20", "&", "&amp;", "'", "[", "]", "{{x}}", "`", "~", "_", "$", "+", "=", ",", ".", "日本", "🙂", "é", "\u00a0", "/", ":", "CON", "md", "!", "@", ";", "^")));
        for (var round = 0; round < 400; round++)
        {
            var folders = Enumerable.Range(1, 6).Select(i => new ArchiveFolder(i, random.Next(i) is var p && p == 0 ? null : p, Name(), null)).ToArray();
            var notes = Enumerable.Range(1, 12).Select(i => Kit.Md(i, Name(), string.Empty)).ToList();
            notes.ForEach(n => n.FolderId = random.Next(7) is var f && f == 0 ? null : f);
            var tree = NoteFileTree.Build(folders, null, notes.Select(n => new TreeNote(n.Id, n.FolderId, NoteFileTree.FileNameOf(n))));
            Assert.Equal(notes.Count, notes.Select(n => FileNames.Key(tree.PathOf(n.Id)!)).Distinct().Count());
            foreach (var note in notes)
            {
                var text = string.Concat(Enumerable.Range(0, 12).Select(_ => Pick("word ", "ü🙂 ", "\n", "\n\n", "\r\n", "- ", "> ", "# ", "| ", "**", "`", "```\n", "    ", "1. ", "\\", "[", "]", "(", "&amp; ", "<b>", "* ", "~~")
                    + (random.Next(3) == 0 ? $"[{Pick("a", "b c", "*x*", "ä", "", "x | y")}](note:{random.Next(1, 16)})" : string.Empty)));
                var path = tree.PathOf(note.Id)!;
                var file = NoteFileLinks.ToFile(NoteType.Markdown, text, path, tree.PathOf);
                Assert.Equal(text, NoteFileLinks.ToNote(NoteType.Markdown, file, path, tree.NoteAt));

                // every link a reader sees has a file now
                Assert.DoesNotContain(MarkdownService.LinkTargets(file), l => l.Url.StartsWith("note:", StringComparison.Ordinal) && long.Parse(l.Url[5..]) <= 12);
                Assert.Equal(MarkdownService.LinkTargets(text).Count(), MarkdownService.LinkTargets(file).Count());
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------------ the exports

    private static Dictionary<string, string> Entries(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        return archive.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }

    private static Note In(Note note, long folder)
    {
        note.FolderId = folder;
        return note;
    }

    [Fact]
    public async Task The_archive_links_its_files_and_not_a_file_without_bytes()
    {
        var notes = new[]
        {
            In(Kit.Md(10, "Code review", "[Tone](note:11) [Page](note:15) [Lost](note:16) [Out](note:99)"), 1),
            In(Kit.Txt(11, "Tone", "[back](note:10)"), 2),
            In(Kit.Rich(15, "Page", "<p>" + Kit.Link(11, "Tone") + "</p>"), 1),
            In(Kit.Note(16, NoteType.Pdf, "Lost"), 1),
        };
        var made = await FolderArchive.WriteAsync("Prompts", 1, [new(1, null, "Prompts", null), new(2, 1, "Building blocks", null)], notes, new Kit.Store(), 1);
        var files = Entries(made.Data);
        Assert.Equal("[Tone](Building%20blocks/Tone.txt) [Page](Page.html) [Lost](note:16) [Out](note:99)", files["Code review.md"]);
        Assert.Equal("[back](../Code%20review.md)", files["Building blocks/Tone.txt"]);
        Assert.Contains("href=\"Building%20blocks/Tone.txt\"", files["Page.html"]);
        var plan = FolderArchive.Read(new MemoryStream(made.Data), 1_000_000, "x");
        Assert.Equal("Building blocks/Tone.txt", plan.Notes.Single(n => n.OldId == 11).Path);
    }

    [Theory]
    [InlineData(ExportFormat.Markdown, "[Tone](B/Tone.md)", ".md")]
    [InlineData(ExportFormat.Html, "<a href=\"B/Tone.html\"", ".html")]
    public async Task A_readable_export_links_its_files_when_it_does_not_copy_the_linked_notes_in(ExportFormat format, string link, string extension)
    {
        var store = new Kit.Store();
        store.Files[4] = [1];
        var pdf = Kit.Note(4, NoteType.File, "Sheet");
        pdf.FileName = "My sheet.pdf";
        var items = new (string, Note)[]
        {
            ("", Kit.Rich(1, "Rich", "<p>" + Kit.Link(2, "Tone") + " " + Kit.Link(4, "Sheet") + " " + Kit.Link(5, "Gone") + " " + Kit.Link(99, "Secret") + "</p>")),
            ("B", Kit.Md(2, "Tone", "[Rich](note:1), `[code](note:1)`")),
            ("", Kit.Md(3, "Mark", "[Tone](note:2)")),
            ("B", pdf),
            ("B", Kit.Note(5, NoteType.File, "Gone")),
        };
        var files = Entries((await Kit.Exporter(store).ExportManyAsync("x", items, format, Kit.Plain, Kit.Nothing)).Data);
        Assert.Equal(["B/My sheet.pdf", "B/Tone" + extension, "Mark" + extension, "Rich" + extension], files.Keys.Order(StringComparer.Ordinal));
        Assert.Contains(link, files["Rich" + extension]);
        Assert.Contains(link, files["Mark" + extension]);
        Assert.Contains("B/My%20sheet.pdf", files["Rich" + extension]);
        Assert.Contains("../Rich" + extension, files["B/Tone" + extension]);
        Assert.DoesNotContain("note:", files["Rich" + extension]);
        Assert.Contains("Secret", files["Rich" + extension]);

        // with the linked notes copied in, and in the other formats, a link is its text as before
        var inlined = Entries((await Kit.Exporter(store).ExportManyAsync("x", items, format, Kit.Inline, Kit.Nothing)).Data);
        Assert.DoesNotContain("B/Tone", inlined["Rich" + extension]);
        var text = Entries((await Kit.Exporter(store).ExportManyAsync("x", items, ExportFormat.Txt, Kit.Plain, Kit.Nothing)).Data);
        Assert.DoesNotContain("B/Tone", text["Rich.txt"]);
    }
}
