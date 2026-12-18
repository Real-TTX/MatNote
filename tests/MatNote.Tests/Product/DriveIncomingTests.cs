using System.Text;
using MatNote.Data;
using MatNote.Services;
using MatNote.Services.Drive;
using MatNote.Services.Export;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatNote.Tests.Product;

/// <summary>What is written, named, moved, made and deleted on the Drive comes back to the notes (docs/DRIVE.md step 3), against a throwaway PostgreSQL and a Drive in memory.</summary>
public sealed class DriveIncomingTests
{
    [Fact]
    public async Task A_text_written_on_the_Drive_is_the_note_with_its_history_and_the_file_stays_as_it_was_written()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var folder = await stage.FolderAsync("A");
        var tone = await stage.NoteAsync("Tone", "kind", folder);
        var plan = await stage.NoteAsync("Plan", "v1");
        await stage.SyncAsync();

        // the way a person writes: another spelling of the path, Windows line ends, a mark of UTF-8
        const string written = "\uFEFFsee [Tone](./A/Tone.md)\r\nand [web](https://example.com)";
        stage.Drive.Edit("MatNote/Plan.md", written);
        var writes = stage.Drive.Writes;
        await stage.SyncAsync();
        var note = (await stage.NotesAsync())["Plan"];
        Assert.Equal($"see [Tone](note:{tone.Id})\r\nand [web](https://example.com)", note.Content);
        Assert.Equal("Drive", note.UpdateSource);
        Assert.Equal("v1", (await stage.Db.NoteVersions.SingleAsync(v => v.NoteId == plan.Id)).Content);
        Assert.Equal(1, await stage.Db.NoteLinks.CountAsync(l => l.SourceNoteId == plan.Id && l.TargetNoteId == tone.Id));
        await stage.SyncAsync();
        Assert.Equal(writes, stage.Drive.Writes); // an editor that has it open sees no other file

        // a favourite is no reason to write it either
        stage.Fresh();
        (await stage.Db.Notes.SingleAsync(n => n.Id == plan.Id)).IsFavorite = true;
        await stage.Db.SaveChangesAsync();
        await stage.SyncAsync();
        Assert.Equal(writes, stage.Drive.Writes);

        // but a linked note with another name is
        await stage.ChangeAsync(tone.Id, n => n.Title = "Voice");
        await stage.SyncAsync();
        Assert.Contains("[Tone](A/Voice.md)", stage.Drive.Files("MatNote")["Plan.md"]);
    }

    [Fact]
    public async Task Both_wrote_and_both_texts_stay()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var note = await stage.NoteAsync("Plan", "v1");
        await stage.SyncAsync();
        for (var round = 1; round <= 2; round++)
        {
            stage.Drive.Edit("MatNote/Plan.md", "there " + round);
            await stage.ChangeAsync(note.Id, n => n.Content = "here " + round);
            await stage.SyncAsync();
        }

        Assert.Equal(new Dictionary<string, string>
        {
            ["Plan (Konflikt Drive 2).md"] = "there 2",
            ["Plan (Konflikt Drive).md"] = "there 1",
            ["Plan.md"] = "here 2",
        }, stage.Drive.Files("MatNote"));
        Assert.Equal(["here 2", "there 1", "there 2"], (await stage.NotesAsync()).Values.Select(n => n.Content).Order(StringComparer.Ordinal));

        // the same text on both sides is no conflict
        stage.Drive.Edit("MatNote/Plan.md", "same");
        await stage.ChangeAsync(note.Id, n => n.Content = "same");
        await stage.SyncAsync();
        Assert.Equal(3, (await stage.NotesAsync()).Count);
    }

    [Fact]
    public async Task Names_and_places_given_on_the_Drive_are_the_titles_and_folders()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var a = await stage.FolderAsync("A");
        var tone = await stage.NoteAsync("Tone", "kind", a);
        var plan = await stage.NoteAsync("Plan", $"[Tone](note:{tone.Id})");
        var both = await stage.NoteAsync("Both", "x");
        await stage.SyncAsync();

        stage.Drive.Rename("MatNote/A/Tone.md", "Voice of 2026.txt");
        stage.Drive.Rename("MatNote/A", "B");
        stage.Drive.Add(stage.Drive.At("MatNote")!.Id, "C", (string?)null);
        stage.Drive.Move("MatNote/B", "MatNote/C");
        stage.Drive.Rename("MatNote/Both.md", "There.md");
        await stage.ChangeAsync(both.Id, n => n.Title = "Here");
        await stage.SyncAsync();

        var notes = await stage.NotesAsync();
        Assert.Equal((tone.Id, NoteType.PlainText), (notes["Voice of 2026"].Id, notes["Voice of 2026"].Type));
        var folders = await stage.Db.Folders.ToDictionaryAsync(f => f.Name);
        Assert.Equal(a, folders["B"].Id);
        Assert.Equal(folders["C"].Id, folders["B"].ParentId);
        Assert.Equal(a, notes["Voice of 2026"].FolderId);
        Assert.Equal(both.Id, notes["Here"].Id); // both gave a name: MatNote's
        Assert.Equal(new Dictionary<string, string>
        {
            ["C/B/Voice of 2026.txt"] = "kind",
            ["Here.md"] = "x",
            ["Plan.md"] = "[Tone](C/B/Voice%20of%202026.txt)", // the links to it follow
        }, stage.Drive.Files("MatNote"));
        Assert.Equal($"[Tone](note:{tone.Id})", notes["Plan"].Content);

        // moved and written in one go: the links lead from where it was
        stage.Drive.Edit("MatNote/Plan.md", "now [Tone](C/B/Voice%20of%202026.txt)");
        stage.Drive.Move("MatNote/Plan.md", "MatNote/C");
        await stage.SyncAsync();
        Assert.Equal($"now [Tone](note:{tone.Id})", (await stage.NotesAsync())["Plan"].Content);
        Assert.Equal("now [Tone](B/Voice%20of%202026.txt)", stage.Drive.Files("MatNote")["C/Plan.md"]);
        Assert.Equal(plan.Id, (await stage.NotesAsync())["Plan"].Id);
    }

    [Fact]
    public async Task New_files_become_notes_in_whatever_order_they_come()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        await stage.SyncAsync();
        var root = stage.Drive.At("MatNote")!.Id;
        stage.Drive.Add(root, "First.md", "[second](Sub/Second.md) [later](Later.md)");
        var sub = stage.Drive.Add(root, "Sub", (string?)null).Id;
        stage.Drive.Add(sub, "Second.md", "[first](../First.md)");
        var pictures = stage.Drive.Add(root, "Pictures", (string?)null).Id;
        stage.Drive.Add(pictures, "cat.png", "png");
        stage.Drive.Add(root, "New folder", (string?)null);
        var hidden = stage.Drive.Add(root, ".obsidian", (string?)null).Id;
        stage.Drive.Add(hidden, "notes.md", "of a program");
        stage.Drive.Add(root, "~$open.txt", "a lock");
        stage.Drive.Add(root, "latin.txt", "x");
        stage.Drive.Edit("MatNote/latin.txt", [0x47, 0x72, 0xFC, 0xDF, 0x65]); // not UTF-8: MatNote could not give it back as it was
        await stage.SyncAsync();

        var notes = await stage.NotesAsync();
        Assert.Equal(["First", "Second"], notes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal($"[second](note:{notes["Second"].Id}) [later](Later.md)", notes["First"].Content);
        Assert.Equal($"[first](note:{notes["First"].Id})", notes["Second"].Content);
        Assert.Equal(["New folder", "Sub"], (await stage.Db.Folders.Select(f => f.Name).ToListAsync()).Order(StringComparer.Ordinal));

        // the file the link waited for
        stage.Drive.Add(root, "Later.md", "here");
        var writes = stage.Drive.Writes;
        await stage.SyncAsync();
        notes = await stage.NotesAsync();
        Assert.Equal($"[second](note:{notes["Second"].Id}) [later](note:{notes["Later"].Id})", notes["First"].Content);
        await stage.SyncAsync();
        Assert.Equal(writes, stage.Drive.Writes);
        Assert.Equal("[second](Sub/Second.md) [later](Later.md)", stage.Drive.Files("MatNote")["First.md"]);
    }

    [Fact]
    public async Task Deleted_on_the_Drive_is_the_trash_and_back_again_on_both_sides()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var folder = await stage.FolderAsync("A");
        var note = await stage.NoteAsync("In", "in", folder);
        var edited = await stage.NoteAsync("Edited", "v1");
        await stage.SyncAsync();
        var item = stage.Drive.At("MatNote/A/In.md")!;

        // deleted there: into MatNote's trash; the same file out of the trash: the same note
        stage.Drive.Trash("MatNote/A/In.md");
        stage.Drive.Trash("MatNote/Edited.md");
        await stage.ChangeAsync(edited.Id, n => n.Content = "v2"); // somebody wrote here meanwhile: it stays, the file is made again
        await stage.SyncAsync();
        Assert.Equal(["Edited"], (await stage.NotesAsync()).Keys);
        Assert.Equal("v2", stage.Drive.Files("MatNote")["Edited.md"]);
        item.IsTrashed = false;
        await stage.SyncAsync();
        Assert.Equal((note.Id, folder), ((await stage.NotesAsync())["In"].Id, (await stage.NotesAsync())["In"].FolderId));

        // deleted here: the file goes into the trash there; the note out of the trash: the same file, with its versions
        await stage.DeleteAsync(note.Id);
        await stage.SyncAsync();
        Assert.True(item.IsTrashed);
        stage.Fresh();
        Assert.True(await stage.Scope.ServiceProvider.GetRequiredService<NoteService>().RestoreAsync(note.Id, 1));
        await stage.SyncAsync();
        Assert.Equal(item.Id, stage.Drive.At("MatNote/A/In.md")!.Id);

        // deleted here, but written there: the note comes back with that
        stage.Drive.Edit("MatNote/A/In.md", "written there");
        await stage.DeleteAsync(note.Id);
        await stage.SyncAsync();
        Assert.Equal("written there", (await stage.NotesAsync())["In"].Content);

        // moved out of the folder: it is no note any more, the file stays where it is
        stage.Drive.Move("MatNote/A/In.md", null);
        await stage.SyncAsync();
        Assert.Equal(["Edited"], (await stage.NotesAsync()).Keys);
        Assert.Equal("written there", stage.Drive.At("In.md")!.Text);

        // an empty directory that goes takes its folder along
        stage.Drive.Trash("MatNote/A");
        await stage.SyncAsync();
        Assert.False(await stage.Db.Folders.AnyAsync());
        Assert.Null(stage.Drive.At("MatNote/A"));
    }

    [Fact]
    public async Task A_folder_deleted_on_the_Drive_stays_when_something_is_still_in_it()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var folder = await stage.FolderAsync("A");
        var sub = await stage.FolderAsync("Sub", folder);
        await stage.NoteAsync("One", "1", folder);
        await stage.NoteAsync("Two", "2", sub);
        var word = await stage.NoteAsync("Rich", "<p>x</p>", folder, NoteType.RichText);
        await stage.SyncAsync();
        stage.Drive.Trash("MatNote/A");
        await stage.SyncAsync();
        Assert.Equal(["Rich"], (await stage.NotesAsync()).Keys);
        Assert.Equal(["A"], await stage.Db.Folders.Select(f => f.Name).ToListAsync());

        stage.Drive.Trash("MatNote");
        var connection = await stage.SyncAsync();
        Assert.Equal((DriveState.Stopped, DriveProblem.FolderGone), (connection!.State, connection.Problem));
        Assert.Equal(word.Id, (await stage.NotesAsync())["Rich"].Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Many_files_that_go_or_come_at_once_are_asked_about(bool remake)
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        for (var i = 0; i < 8; i++)
        {
            await stage.NoteAsync("Note " + i, "x" + i);
        }

        await stage.SyncAsync();
        for (var i = 0; i < 6; i++)
        {
            stage.Drive.Trash($"MatNote/Note {i}.md");
        }

        var connection = await stage.SyncAsync();
        Assert.Equal((DriveState.Stopped, DriveProblem.ManyFilesGone, 6), (connection!.State, connection.Problem, connection.ProblemCount));
        Assert.Equal(8, (await stage.NotesAsync()).Count);
        await (remake ? stage.Connections.RemakeFilesAsync(1) : stage.Connections.AllowNoteRemovalsAsync(1));
        connection = await stage.SyncAsync();
        Assert.Equal((DriveState.Active, false, false), (connection!.State, connection.RemakeFiles, connection.AllowNoteRemovals));
        Assert.Equal(remake ? 8 : 2, (await stage.NotesAsync()).Count);
        Assert.Equal(remake ? 8 : 2, stage.Drive.Files("MatNote").Count);

        var root = stage.Drive.At("MatNote")!.Id;
        for (var i = 0; i <= DriveSync.ManyArrivals; i++)
        {
            stage.Drive.Add(root, $"Other {i}.txt", "o" + i);
        }

        connection = await stage.SyncAsync();
        Assert.Equal((DriveState.Stopped, DriveProblem.ManyFilesNew, DriveSync.ManyArrivals + 1), (connection!.State, connection.Problem, connection.ProblemCount));
        await stage.Connections.AllowArrivalsAsync(1);
        Assert.Equal(DriveState.Active, (await stage.SyncAsync())!.State);
        Assert.Equal(DriveSync.ManyArrivals + 1 + (remake ? 8 : 2), (await stage.NotesAsync()).Count);
    }

    [Fact]
    public async Task A_file_that_is_no_text_any_more_is_left_alone_until_the_person_writes_over_it()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var note = await stage.NoteAsync("Plan", "v1");
        await stage.SyncAsync();
        byte[] latin = [0x47, 0x72, 0xFC, 0xDF, 0x65];
        stage.Drive.Edit("MatNote/Plan.md", latin);
        await stage.ChangeAsync(note.Id, n => n.Content = "v2");
        await stage.SyncAsync();
        Assert.Equal(latin, stage.Drive.At("MatNote/Plan.md")!.Versions[^1]);
        Assert.Equal((1, 1), await stage.Connections.FilesAsync((await stage.Connections.FindAsync(1))!));
        Assert.Equal([(note.Id, "Plan")], await stage.Connections.ChangedAsync((await stage.Connections.FindAsync(1))!, 10));

        await stage.Connections.OverwriteAsync(1);
        await stage.SyncAsync();
        Assert.Equal("v2", stage.Drive.Files("MatNote")["Plan.md"]);
        Assert.Equal((1, 0), await stage.Connections.FilesAsync((await stage.Connections.FindAsync(1))!));
    }

    [Fact]
    public async Task A_protected_file_comes_and_goes_as_its_bytes()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        await stage.SyncAsync();
        var bytes = Convert.FromBase64String(DriveSyncTests.Encrypted);
        stage.Drive.Add(stage.Drive.At("MatNote")!.Id, "Diary.txts", "not yet");
        stage.Drive.Add(stage.Drive.At("MatNote")!.Id, "Fake.txts", "no protected note");
        stage.Drive.Edit("MatNote/Diary.txts", bytes);
        await stage.SyncAsync();
        var note = Assert.Single((await stage.NotesAsync()).Values);
        Assert.Equal(("Diary", NoteType.Protected, ""), (note.Title, note.Type, note.Content));
        Assert.Equal(bytes, await stage.Db.NoteFiles.Select(f => f.Data).SingleAsync());

        var other = (byte[])bytes.Clone();
        other[^1] ^= 1;
        stage.Drive.Edit("MatNote/Diary.txts", other);
        await stage.SyncAsync();
        stage.Fresh();
        Assert.Equal(other, await stage.Db.NoteFiles.Select(f => f.Data).SingleAsync());
        Assert.Equal(other, stage.Drive.At("MatNote/Diary.txts")!.Versions[^1]);
    }

    [Fact]
    public async Task After_a_restore_the_newer_text_of_the_Drive_comes_back()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var note = await stage.NoteAsync("Plan", "old");
        await stage.SyncAsync();
        var row = await stage.Db.DriveFiles.AsNoTracking().SingleAsync(f => f.NoteId != null);
        await stage.ChangeAsync(note.Id, n => n.Content = "new");
        await stage.NoteAsync("Later", "made after the backup");
        await stage.SyncAsync();

        // the backup: the notes and what was known of the files as they were
        stage.Fresh();
        await stage.Db.Notes.Where(n => n.Title == "Later").ExecuteDeleteAsync();
        await stage.Db.DriveFiles.Where(f => f.NoteId != null && f.Id != row.Id).ExecuteDeleteAsync();
        await stage.Db.Notes.ExecuteUpdateAsync(s => s.SetProperty(n => n.Content, "old").SetProperty(n => n.UpdateDate, row.NoteDate!.Value));
        await stage.Db.DriveFiles.Where(f => f.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.Sha256, row.Sha256).SetProperty(f => f.NoteHash, row.NoteHash).SetProperty(f => f.NoteDate, row.NoteDate));
        await DriveConnectionService.PauseAllAsync(stage.Db);
        await stage.Connections.ResumeAsync(1);
        await stage.SyncAsync();
        var notes = await stage.NotesAsync();
        Assert.Equal(("new", "made after the backup"), (notes["Plan"].Content, notes["Later"].Content));
    }

    [Fact]
    public async Task Files_of_the_version_before_go_on_without_a_change()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var folder = await stage.FolderAsync("A/B");
        await stage.NoteAsync("One", "1", folder);
        var two = await stage.NoteAsync("Two", "2");
        await stage.SyncAsync();
        await stage.Db.DriveFiles.ExecuteUpdateAsync(s => s.SetProperty(f => f.ParentItemId, 0).SetProperty(f => f.Title, "").SetProperty(f => f.NoteHash, ""));
        var writes = stage.Drive.Writes;
        await stage.SyncAsync();
        Assert.Equal((writes, 2), (stage.Drive.Writes, (await stage.NotesAsync()).Count));

        // written on both sides since: both texts stay
        await stage.Db.DriveFiles.ExecuteUpdateAsync(s => s.SetProperty(f => f.ParentItemId, 0).SetProperty(f => f.Title, "").SetProperty(f => f.NoteHash, ""));
        stage.Drive.Edit("MatNote/Two.md", "there");
        await stage.ChangeAsync(two.Id, n => n.Content = "here");
        await stage.SyncAsync();
        Assert.Equal(("here", "there"), (stage.Drive.Files("MatNote")["Two.md"], stage.Drive.Files("MatNote")["Two (Konflikt Drive).md"]));
    }

    [Fact]
    public async Task Only_changes_that_concern_the_notes_ask_for_a_sync()
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        await stage.NoteAsync("Plan", "x");
        var wake = new DriveWake();
        var worker = new DriveSyncWorker(stage.Services.GetRequiredService<IServiceScopeFactory>(), wake, NullLogger<DriveSyncWorker>.Instance);
        async Task<bool> LookAsync()
        {
            stage.Fresh();
            return (await worker.LookAsync(stage.Db, stage.Drive, await stage.Db.DriveConnections.AsNoTracking().SingleAsync(), default)).Concerns;
        }

        await stage.SyncAsync();
        await LookAsync();
        await stage.NoteAsync("Second", "y");
        await stage.SyncAsync();
        Assert.False(await LookAsync()); // MatNote wrote that itself
        stage.Drive.Add(null, "elsewhere.md", "x");
        stage.Drive.Add(stage.Drive.At("MatNote")!.Id, "cat.png", "x");
        Assert.False(await LookAsync());
        stage.Drive.Edit("MatNote/Plan.md", "written there");
        Assert.True(await LookAsync());
        await stage.SyncAsync();
        stage.Drive.Trash("MatNote/Plan.md");
        Assert.True(await LookAsync());
        await stage.SyncAsync();
        stage.Drive.Add(stage.Drive.At("MatNote")!.Id, "new.txt", "x");
        Assert.True(await LookAsync());
        await stage.SyncAsync();
        await stage.Db.DriveConnections.ExecuteUpdateAsync(s => s.SetProperty(c => c.Cursor, "lost"));
        Assert.True(await LookAsync()); // the Drive forgot the cursor: everything may have changed
        Assert.False(await LookAsync());
    }

    /// <summary>The runs by chance: 1 to 4, or those of <c>MATNOTE_TEST_SEEDS</c> ("5-40") after a change of the sync.</summary>
    public static TheoryData<int> Seeds()
    {
        var range = (Environment.GetEnvironmentVariable("MATNOTE_TEST_SEEDS") ?? "1-4").Split('-').Select(int.Parse).ToArray();
        return [.. Enumerable.Range(range[0], range[^1] - range[0] + 1)];
    }

    /// <summary>
    /// Changes by chance on both sides (always the same ones), on a connection that breaks before or after a call did its work. In the end both sides say the same, nothing is
    /// there twice, a run without a change does nothing – and no text a person wrote is lost: it is a note, in the history or the trash of MatNote, or on the Drive.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Whatever_happens_on_both_sides_they_end_up_the_same(int seed)
    {
        await using var stage = await DriveStage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var random = new Random(seed);
        T Any<T>(IReadOnlyList<T> from) => from[random.Next(from.Count)];
        string[] names = ["Plan", "plan", "A/B", "A:B", "Tone", "Ä b (1)", "CON", "50% #1", "x"];
        string[] files = ["Plan.md", "Tone (2).md", "ä b.txt", "50% #1.md", "A b.md", "x"];
        var root = stage.Drive.At("MatNote")!.Id;
        stage.Drive.Add(root, "cat.png", "theirs");
        var words = new List<string>();
        string Word()
        {
            words.Add($"w{seed}x{words.Count}w");
            return words[^1];
        }

        for (var round = 0; round < 20; round++)
        {
            for (var step = 0; step < 5; step++)
            {
                if (random.Next(2) == 0)
                {
                    await HereAsync();
                }
                else
                {
                    There();
                }
            }

            // what both sides say before they meet
            stage.Fresh();
            var said = words.Where(string.Join('\n', (await stage.Db.Notes.AsNoTracking().Select(n => n.Content).ToListAsync()).Concat(stage.Drive.Files("MatNote").Values)).Contains).ToList();
            stage.Drive.Fail = _ => random.Next(10) == 0 ? new DriveException(DriveFailure.Unreachable, "cut off") : null;
            await GoOnAsync();
            await GoOnAsync();
            stage.Drive.Fail = null;
            await GoOnAsync();
            var connection = await GoOnAsync();
            Assert.Equal((DriveState.Active, DriveProblem.None), (connection!.State, connection.Problem));
            await CompareAsync(said);
        }

        async Task<DriveConnection?> GoOnAsync()
        {
            var connection = await stage.SyncAsync();
            if (connection is { State: DriveState.Stopped })
            {
                await (connection.Problem == DriveProblem.ManyRemovals ? stage.Connections.AllowRemovalsAsync(1) : stage.Connections.AllowNoteRemovalsAsync(1));
                connection = await stage.SyncAsync();
            }

            return connection;
        }

        async Task HereAsync()
        {
            stage.Fresh();
            var folders = await stage.Db.Folders.OrderBy(f => f.Id).ToListAsync();
            var notes = await stage.Db.Notes.OrderBy(n => n.Id).ToListAsync();
            long? folder = folders.Count > 0 && random.Next(3) > 0 ? Any(folders).Id : null;
            var text = (notes.Count > 0 ? $"[l](note:{Any(notes).Id}) " : string.Empty) + Word();
            switch (random.Next(8))
            {
                case 0 when folders.Count < 6:
                    await stage.FolderAsync(Any(names), folder);
                    break;
                case 1 when folders.Count > 0:
                    Any(folders).Name = Any(names);
                    await stage.Db.SaveChangesAsync();
                    break;
                case 2 when folders.Count > 1:
                    var moved = Any(folders);
                    if (!FolderTree.SelfAndDescendants([.. folders.Select(f => new FolderRef(f.Id, f.ParentId))], moved.Id).Contains(folder ?? 0))
                    {
                        moved.ParentId = folder;
                        await stage.Db.SaveChangesAsync();
                    }

                    break;
                case 3 when notes.Count > 0:
                    await stage.ChangeAsync(Any(notes).Id, n => (n.Title, n.FolderId) = (Any(names), folder));
                    break;
                case 4 or 5 when notes.Count > 0:
                    await stage.ChangeAsync(Any(notes).Id, n => n.Content = text);
                    break;
                case 6 when notes.Count > 5:
                    await stage.DeleteAsync(Any(notes).Id);
                    break;
                default:
                    await stage.NoteAsync(Any(names), text, folder, random.Next(4) == 0 ? NoteType.PlainText : NoteType.Markdown);
                    break;
            }
        }

        void There()
        {
            bool Below(FakeDrive.Node n) => !n.IsTrashed && n.ParentId is { } p && (p == root || Below(stage.Drive.Nodes[p]));
            var all = stage.Drive.Nodes.Values.Where(Below).OrderBy(n => n.Id).ToList();
            var dirs = all.Where(n => n.IsFolder).ToList();
            var texts = all.Where(n => !n.IsFolder && n.Name != "cat.png").ToList();
            var parent = dirs.Count > 0 && random.Next(3) > 0 ? Any(dirs).Id : root;
            bool Free(long? at, string name, long self = 0) => all.All(n => n.ParentId != at || n.Id == self || !string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
            var name = Any(files);
            switch (random.Next(7))
            {
                case 0 when Free(parent, name) && Path.HasExtension(name):
                    stage.Drive.Add(parent, name, $"[p]({name}) " + Word());
                    break;
                case 1 when dirs.Count < 8 && Free(parent, "New"):
                    stage.Drive.Add(parent, "New", (string?)null);
                    break;
                case 2 when all.Count > 1:
                    var renamed = Any(all);
                    var to = renamed.IsFolder ? Path.GetFileNameWithoutExtension(name) : name;
                    if (renamed.Name != "cat.png" && Free(renamed.ParentId, to, renamed.Id) && (renamed.IsFolder || Path.HasExtension(to)))
                    {
                        renamed.Name = to;
                    }

                    break;
                case 3 when all.Count > 1:
                    var moved = Any(all);
                    var inside = false;
                    for (var at = parent; at != root; at = stage.Drive.Nodes[at].ParentId!.Value)
                    {
                        inside |= at == moved.Id;
                    }

                    if (!inside && Free(parent, moved.Name, moved.Id) && moved.Name != "cat.png")
                    {
                        moved.ParentId = parent;
                    }

                    break;
                case 4 when texts.Count > 4 && random.Next(2) == 0:
                    Any(texts).IsTrashed = true;
                    break;
                default:
                    if (texts.Count > 0)
                    {
                        Any(texts).Versions.Add(Encoding.UTF8.GetBytes(Word()));
                    }

                    break;
            }
        }

        async Task CompareAsync(List<string> said)
        {
            stage.Fresh();
            var there = stage.Drive.Files("MatNote");
            var notes = await stage.Db.Notes.AsNoTracking().ToListAsync();
            var rows = await stage.Db.DriveFiles.AsNoTracking().Where(f => f.NoteId != null && !f.IsGone).ToDictionaryAsync(f => f.NoteId!.Value, f => f.ItemId);
            Assert.Equal(notes.Select(n => n.Id).Order(), rows.Keys.Order());
            Assert.Equal(notes.Count + 1, there.Count);
            string PathOf(long item) => stage.Drive.Nodes[item] is var n && n.ParentId == root ? n.Name : PathOf(n.ParentId!.Value) + "/" + n.Name;
            var byPath = notes.ToDictionary(n => FileNames.Key(PathOf(rows[n.Id])), n => n.Id);
            foreach (var note in notes)
            {
                var path = PathOf(rows[note.Id]);
                var back = NoteFileLinks.ToNote(note.Type, there[path], path, p => byPath.TryGetValue(FileNames.Key(p), out var id) ? id : null,
                    url => url.StartsWith(DriveStage.Address, StringComparison.Ordinal) ? long.Parse(url[DriveStage.Address.Length..]) : null);
                Assert.Equal(note.Content, back);
            }

            Assert.DoesNotContain(there.Keys, k => k.Contains("~matnote", StringComparison.Ordinal));
            var kept = string.Join('\n', (await stage.Db.Notes.IgnoreQueryFilters().AsNoTracking().Select(n => n.Content).ToListAsync())
                .Concat(await stage.Db.NoteVersions.AsNoTracking().Select(v => v.Content).ToListAsync())
                .Concat(stage.Drive.Nodes.Values.Where(n => !n.IsFolder).SelectMany(n => n.Versions).Select(Encoding.UTF8.GetString)));
            Assert.Equal([], said.Where(w => !kept.Contains(w, StringComparison.Ordinal)));
            var writes = stage.Drive.Writes;
            var before = await stage.Db.Notes.MaxAsync(n => (DateTime?)n.UpdateDate);
            await stage.SyncAsync();
            stage.Fresh();
            Assert.Equal((writes, before), (stage.Drive.Writes, await stage.Db.Notes.MaxAsync(n => (DateTime?)n.UpdateDate)));
        }
    }
}
