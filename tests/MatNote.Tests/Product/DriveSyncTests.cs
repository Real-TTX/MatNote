using System.Net;
using System.Text.Json;
using MatNote.Data;
using MatNote.Services;
using MatNote.Services.Drive;
using MatNote.Services.Export;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatNote.Tests.Product;

/// <summary>The notes of a person as files on their Drive (docs/DRIVE.md section 5), against a throwaway PostgreSQL and a Drive in memory.</summary>
public sealed class DriveSyncTests
{
    private const string Address = "https://notes.example/Notes/View?id=";

    private static readonly string Encrypted = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Note", "encryption.json")))
        .RootElement.GetProperty("cases")[0].GetProperty("file").GetString()!;

    /// <summary>A MatNote with a person, a Drive and their connection.</summary>
    private sealed class Stage : IAsyncDisposable
    {
        private readonly TempDatabase _database;

        private Stage(TempDatabase database, ServiceProvider services)
        {
            _database = database;
            Services = services;
            Scope = services.CreateScope();
        }

        public ServiceProvider Services { get; }

        public IServiceScope Scope { get; private set; }

        public FakeDrive Drive => (FakeDrive)Services.GetRequiredService<IDriveClients>();

        public NoteDb Db => Scope.ServiceProvider.GetRequiredService<NoteDb>();

        public DriveConnectionService Connections => Scope.ServiceProvider.GetRequiredService<DriveConnectionService>();

        public static async Task<Stage?> CreateAsync(bool connect = true)
        {
            if (TempDatabase.Server() is not { } server)
            {
                return null;
            }

            var database = await TempDatabase.CreateAsync(server);
            var services = await new FakeNoteHost(database.ConnectionString).ServicesAsync(s => s.AddSingleton<IDriveClients>(new FakeDrive()));
            var stage = new Stage(database, services);
            if (connect)
            {
                await stage.ConnectAsync();
            }

            return stage;
        }

        public async Task ConnectAsync(long? folder = null, string path = "MatNote")
        {
            var connection = await Connections.SignedInAsync(1, new DriveSignedIn(DriveKind.MatDrive, "https://drive.example", "alex@example.com", "secret", "MatNote (test)"));
            await Connections.SetUpAsync(connection, folder, DriveConnectionService.PathParts(path)!, Address);
        }

        /// <summary>A new request: nothing of the last one is remembered.</summary>
        public void Fresh()
        {
            Scope.Dispose();
            Scope = Services.CreateScope();
        }

        public async Task<Note> NoteAsync(string title, string content, long? folder = null, NoteType type = NoteType.Markdown)
        {
            var note = new Note { OwnerId = 1, CreateUserId = 1, Title = title, Type = type, FolderId = folder, Content = content };
            await Scope.ServiceProvider.GetRequiredService<NoteService>().SaveAsync(note, null, null);
            return note;
        }

        public async Task ChangeAsync(long id, Action<Note> change)
        {
            Fresh();
            var note = await Db.Notes.SingleAsync(n => n.Id == id);
            change(note);
            await Scope.ServiceProvider.GetRequiredService<NoteService>().SaveAsync(note, null, null);
        }

        public async Task<long> FolderAsync(string name, long? parent = null)
        {
            var folder = new Folder { OwnerId = 1, Name = name, ParentId = parent };
            Db.Folders.Add(folder);
            await Db.SaveChangesAsync();
            return folder.Id;
        }

        public async Task DeleteAsync(params long[] ids)
        {
            Fresh();
            foreach (var note in await Db.Notes.Where(n => ids.Contains(n.Id)).ToListAsync())
            {
                await Scope.ServiceProvider.GetRequiredService<NoteService>().DeleteAsync(note);
            }
        }

        /// <summary>One run in the way the worker does it.</summary>
        public async Task<DriveConnection?> SyncAsync()
        {
            Fresh();
            var worker = new DriveSyncWorker(Services.GetRequiredService<IServiceScopeFactory>(), new DriveWake(), NullLogger<DriveSyncWorker>.Instance);
            if (await Db.DriveConnections.AsNoTracking().FirstOrDefaultAsync() is { } before)
            {
                await worker.RunOneAsync(before.Id, CancellationToken.None);
            }

            return await Db.DriveConnections.AsNoTracking().FirstOrDefaultAsync();
        }

        public async ValueTask DisposeAsync()
        {
            Scope.Dispose();
            await Services.DisposeAsync();
            await _database.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_notes_become_files_with_links_and_a_second_run_does_nothing()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var prompts = await stage.FolderAsync("Prompts");
        var blocks = await stage.FolderAsync("Building blocks", prompts);
        await stage.FolderAsync("Empty");
        var tone = await stage.NoteAsync("Tone", "kind", blocks);
        var rich = await stage.NoteAsync("Rich", "<p>x</p>", null, NoteType.RichText);
        await stage.NoteAsync("Code review", $"[Tone](note:{tone.Id}) and [Rich](note:{rich.Id})", prompts);
        await stage.NoteAsync("Ideas", "one", null, NoteType.PlainText);

        var connection = await stage.SyncAsync();
        Assert.Equal((DriveState.Active, DriveProblem.None), (connection!.State, connection.Problem));
        Assert.NotNull(connection.LastSyncDate);
        Assert.Equal(new Dictionary<string, string>
        {
            ["Ideas.txt"] = "one",
            ["Prompts/Building blocks/Tone.md"] = "kind",
            ["Prompts/Code review.md"] = $"[Tone](Building%20blocks/Tone.md) and [Rich]({Address}{rich.Id})",
        }, stage.Drive.Files("MatNote"));
        Assert.NotNull(stage.Drive.At("MatNote/Empty"));

        var writes = stage.Drive.Writes;
        await stage.SyncAsync();
        Assert.Equal(writes, stage.Drive.Writes);
    }

    [Fact]
    public async Task A_rename_keeps_the_file_and_writes_the_links_to_it_anew()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var folder = await stage.FolderAsync("A");
        var tone = await stage.NoteAsync("Tone", "kind", folder);
        var main = await stage.NoteAsync("Main", $"[Tone](note:{tone.Id})");
        await stage.SyncAsync();
        var item = stage.Drive.At("MatNote/A/Tone.md")!.Id;

        await stage.ChangeAsync(tone.Id, n => n.Title = "Voice (new)");
        await stage.SyncAsync();
        Assert.Equal(item, stage.Drive.At("MatNote/A/Voice (new).md")!.Id);
        Assert.Equal("[Tone](A/Voice%20%28new%29.md)", stage.Drive.Files("MatNote")["Main.md"]);

        // the folder gets another name and the note goes to the top: the same file again
        (await stage.Db.Folders.SingleAsync()).Name = "B";
        await stage.Db.SaveChangesAsync();
        await stage.ChangeAsync(main.Id, n => n.FolderId = folder);
        await stage.ChangeAsync(tone.Id, n => n.FolderId = null);
        await stage.SyncAsync();
        Assert.Equal(item, stage.Drive.At("MatNote/Voice (new).md")!.Id);
        Assert.Equal("[Tone](../Voice%20%28new%29.md)", stage.Drive.Files("MatNote")["B/Main.md"]);
        Assert.Null(stage.Drive.At("MatNote/A"));
    }

    [Fact]
    public async Task Two_notes_change_their_names_and_one_title_twice_stays_apart()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var a = await stage.NoteAsync("One", "1");
        var b = await stage.NoteAsync("Two", "2");
        var first = await stage.NoteAsync("Plan", "first");
        var second = await stage.NoteAsync("plan", "second");
        await stage.SyncAsync();
        var files = stage.Drive.Files("MatNote");
        Assert.Equal(4, files.Count);
        var secondPath = files.Single(f => f.Value == "second").Key;

        await stage.ChangeAsync(a.Id, n => n.Title = "Two");
        await stage.ChangeAsync(b.Id, n => n.Title = "One");
        await stage.DeleteAsync(files.First(f => f.Value == "first").Key == "Plan.md" ? first.Id : second.Id);
        await stage.SyncAsync();
        files = stage.Drive.Files("MatNote");
        Assert.Equal(("1", "2", 3), (files["Two.md"], files["One.md"], files.Count));
        if (secondPath != "plan.md")
        {
            Assert.Equal("second", files[secondPath]); // the number stays: a link from outside keeps working
        }
    }

    [Fact]
    public async Task What_is_not_MatNotes_is_never_touched()
    {
        await using var stage = await Stage.CreateAsync(connect: false);
        if (stage is null)
        {
            return;
        }

        var root = stage.Drive.Add(null, "MatNote", (string?)null);
        var prompts = stage.Drive.Add(root.Id, "Prompts", (string?)null);
        stage.Drive.Add(prompts.Id, "Tone.md", "somebody else's");
        stage.Drive.Add(prompts.Id, "Same.md", "same");
        stage.Drive.Add(root.Id, "Work", "a file, not a folder");
        await stage.ConnectAsync();

        var folder = await stage.FolderAsync("Prompts");
        var work = await stage.FolderAsync("Work");
        await stage.NoteAsync("Tone", "mine", folder);
        var same = await stage.NoteAsync("Same", "same", folder);
        await stage.NoteAsync("Job", $"[Same](note:{same.Id})", work);
        await stage.SyncAsync();
        Assert.Equal(new Dictionary<string, string>
        {
            ["Prompts/Same.md"] = "same", // exactly the note: taken over, not made twice
            ["Prompts/Tone (2).md"] = "mine",
            ["Prompts/Tone.md"] = "somebody else's",
            ["Work"] = "a file, not a folder",
            ["Work (2)/Job.md"] = "[Same](../Prompts/Same.md)",
        }, stage.Drive.Files("MatNote"));

        // the folder goes in MatNote: its directory stays, somebody else has a file in it
        stage.Fresh();
        await stage.Scope.ServiceProvider.GetRequiredService<FolderService>().DeleteTreeAsync(await stage.Db.Folders.SingleAsync(f => f.Id == folder));
        await stage.SyncAsync();
        Assert.Equal(["Prompts/Tone.md", "Work", "Work (2)/Job.md"], stage.Drive.Files("MatNote").Keys);
        Assert.Equal($"[Same]({Address}{same.Id})", stage.Drive.Files("MatNote")["Work (2)/Job.md"]);
    }

    [Fact]
    public async Task A_file_that_was_changed_on_the_Drive_is_kept_until_the_person_says_so()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var note = await stage.NoteAsync("Plan", "v1");
        await stage.SyncAsync();
        stage.Drive.Edit("MatNote/Plan.md", "changed there");
        await stage.ChangeAsync(note.Id, n => n.Content = "v2");
        await stage.SyncAsync();
        Assert.Equal("changed there", stage.Drive.Files("MatNote")["Plan.md"]);
        var connection = (await stage.Connections.FindAsync(1))!;
        Assert.Equal((1, 1), await stage.Connections.FilesAsync(connection));
        Assert.Equal([(note.Id, "Plan")], await stage.Connections.ChangedAsync(connection, 10));

        await stage.Connections.OverwriteAsync(1);
        await stage.SyncAsync();
        Assert.Equal("v2", stage.Drive.Files("MatNote")["Plan.md"]);
        Assert.Equal(3, stage.Drive.At("MatNote/Plan.md")!.Versions.Count); // the Drive still has what was written there
        Assert.Equal((1, 0), await stage.Connections.FilesAsync((await stage.Connections.FindAsync(1))!));
        Assert.False((await stage.Connections.FindAsync(1))!.AllowOverwrite);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_note_that_gets_a_password_leaves_no_readable_file(bool changedThere)
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var note = await stage.NoteAsync("Diary", "secret text");
        await stage.ChangeAsync(note.Id, n => n.Content = "more secret text");
        await stage.SyncAsync();
        var readable = stage.Drive.At("MatNote/Diary.md")!.Id;
        if (changedThere)
        {
            stage.Drive.Edit("MatNote/Diary.md", "written on the Drive");
        }

        stage.Fresh();
        var bytes = Convert.FromBase64String(Encrypted);
        Assert.Null(await stage.Scope.ServiceProvider.GetRequiredService<ProtectedNotes>().ProtectAsync(await stage.Db.Notes.SingleAsync(), bytes, 1_000_000));
        await stage.SyncAsync();
        Assert.Equal(["Diary.txts"], stage.Drive.Files("MatNote").Keys);
        if (changedThere)
        {
            Assert.True(stage.Drive.Nodes[readable].IsTrashed); // a text that is nowhere else is never lost
        }
        else
        {
            Assert.DoesNotContain(readable, stage.Drive.Nodes.Keys); // with every version
        }

        // the password goes again: the note is readable, the file too
        stage.Fresh();
        Assert.Null(await stage.Scope.ServiceProvider.GetRequiredService<ProtectedNotes>().UnprotectAsync(await stage.Db.Notes.SingleAsync(), "open"));
        await stage.SyncAsync();
        Assert.Equal(new Dictionary<string, string> { ["Diary.md"] = "open" }, stage.Drive.Files("MatNote"));
    }

    [Fact]
    public async Task Many_notes_that_go_at_once_are_asked_about()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var ids = new List<long>();
        for (var i = 0; i < 8; i++)
        {
            ids.Add((await stage.NoteAsync("Note " + i, "x")).Id);
        }

        await stage.SyncAsync();
        await stage.DeleteAsync(ids[0]);
        await stage.SyncAsync();
        Assert.Equal(7, stage.Drive.Files("MatNote").Count); // one goes as it is, into the trash
        Assert.Single(stage.Drive.Nodes.Values, n => n.IsTrashed);

        await stage.DeleteAsync([.. ids.Skip(1).Take(5)]);
        var connection = await stage.SyncAsync();
        Assert.Equal((DriveState.Stopped, DriveProblem.ManyRemovals, 5), (connection!.State, connection.Problem, connection.ProblemCount));
        Assert.Equal(7, stage.Drive.Files("MatNote").Count);

        await stage.Connections.AllowRemovalsAsync(1);
        connection = await stage.SyncAsync();
        Assert.Equal((DriveState.Active, false), (connection!.State, connection.AllowRemovals));
        Assert.Equal(2, stage.Drive.Files("MatNote").Count);
    }

    [Fact]
    public async Task What_was_deleted_on_the_Drive_comes_back_and_a_missing_folder_is_asked_about()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var folder = await stage.FolderAsync("A");
        await stage.NoteAsync("In", "in", folder);
        await stage.NoteAsync("Top", "top");
        await stage.SyncAsync();
        stage.Drive.At("MatNote/A")!.IsTrashed = true;
        stage.Drive.At("MatNote/Top.md")!.ParentId = null; // moved out of the folder: it is put back
        await stage.SyncAsync();
        Assert.Equal(new Dictionary<string, string> { ["A/In.md"] = "in", ["Top.md"] = "top" }, stage.Drive.Files("MatNote"));

        stage.Drive.At("MatNote")!.IsTrashed = true;
        var connection = await stage.SyncAsync();
        Assert.Equal((DriveState.Stopped, DriveProblem.FolderGone), (connection!.State, connection.Problem));
        await stage.Connections.ChooseAgainAsync(1);
        await stage.ConnectAsync(path: "Documents/Notes");
        await stage.SyncAsync();
        Assert.Equal(2, stage.Drive.Files("Documents/Notes").Count);
    }

    [Fact]
    public async Task One_folder_alone_and_links_out_of_it()
    {
        await using var stage = await Stage.CreateAsync(connect: false);
        if (stage is null)
        {
            return;
        }

        var prompts = await stage.FolderAsync("Prompts");
        var sub = await stage.FolderAsync("Sub", prompts);
        var outside = await stage.NoteAsync("Outside", "x");
        var inside = await stage.NoteAsync("Inside", $"[o](note:{outside.Id})", sub);
        await stage.NoteAsync("Top", $"[i](note:{inside.Id})", prompts);
        await stage.ConnectAsync(prompts);
        await stage.SyncAsync();
        Assert.Equal(new Dictionary<string, string> { ["Sub/Inside.md"] = $"[o]({Address}{outside.Id})", ["Top.md"] = "[i](Sub/Inside.md)" }, stage.Drive.Files("MatNote"));
    }

    [Fact]
    public async Task Disconnecting_leaves_the_files_or_takes_them_along()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var folder = await stage.FolderAsync("A");
        await stage.NoteAsync("In", "in", folder);
        await stage.SyncAsync();
        await stage.Connections.DisconnectAsync(1, withFiles: false);
        Assert.Null(await stage.SyncAsync());
        Assert.Single(stage.Drive.Files("MatNote"));
        Assert.False(await stage.Db.DriveFiles.AnyAsync());

        // connected again: the same files, none twice
        await stage.ConnectAsync();
        await stage.SyncAsync();
        Assert.Single(stage.Drive.Files("MatNote"));
        stage.Drive.Add(stage.Drive.At("MatNote/A")!.Id, "mine.txt", "not MatNote's");
        await stage.Connections.DisconnectAsync(1, withFiles: true);
        Assert.Null(await stage.SyncAsync());
        Assert.Equal(["A/mine.txt"], stage.Drive.Files("MatNote").Keys);
        Assert.Equal(1, await stage.Db.Notes.CountAsync());
    }

    [Fact]
    public async Task A_Drive_that_does_not_answer_is_tried_again_and_one_that_forgot_us_asks_for_a_sign_in()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        await stage.NoteAsync("Plan", "x");
        foreach (var (failure, problem, minutes) in new[] { (DriveFailure.Unreachable, DriveProblem.Unreachable, 1), (DriveFailure.Full, DriveProblem.Full, 5), (DriveFailure.Refused, DriveProblem.Refused, 15) })
        {
            stage.Drive.Down = failure;
            var down = await stage.SyncAsync();
            Assert.Equal((DriveState.Active, problem), (down!.State, down.Problem));
            Assert.InRange((down.NextTryDate!.Value - DateTime.UtcNow).TotalMinutes, minutes - 0.5, minutes + 0.1);
        }

        stage.Drive.Down = DriveFailure.SignedOut;
        Assert.Equal(DriveState.SignedOut, (await stage.SyncAsync())!.State);

        // signed in again as the same account: it goes on
        stage.Drive.Down = null;
        await stage.Connections.SignedInAsync(1, new DriveSignedIn(DriveKind.MatDrive, "https://drive.example", "alex@example.com", "secret2", "MatNote (test)"));
        var up = await stage.SyncAsync();
        Assert.Equal((DriveState.Active, DriveProblem.None, 0), (up!.State, up.Problem, up.Failures));
        Assert.Null(up.NextTryDate);
        Assert.Single(stage.Drive.Files("MatNote"));
        Assert.DoesNotContain("secret", up.Secret);

        // a restored backup waits
        Assert.Equal(1, await DriveConnectionService.PauseAllAsync(stage.Db));
        var paused = await stage.SyncAsync();
        Assert.Equal((DriveState.Paused, DriveProblem.Restored), (paused!.State, paused.Problem));
    }

    [Fact]
    public async Task A_request_while_a_run_begins_is_not_lost()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        // the page read the record before the run took the request back
        var read = (await stage.Connections.FindAsync(1))!;
        Assert.True(read.IsRequested);
        await stage.Db.DriveConnections.ExecuteUpdateAsync(s => s.SetProperty(c => c.IsRequested, false));
        await stage.Connections.RequestAsync(1);
        Assert.True(await stage.Db.DriveConnections.AsNoTracking().Select(c => c.IsRequested).SingleAsync());
    }

    [Fact]
    public async Task A_sync_waits_until_the_notes_are_left_alone()
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var worker = new DriveSyncWorker(stage.Services.GetRequiredService<IServiceScopeFactory>(), new DriveWake(), NullLogger<DriveSyncWorker>.Instance);
        var now = DateTime.UtcNow;
        Assert.Single(await worker.DueAsync(now, default)); // just connected
        await stage.SyncAsync();
        Assert.Empty(await worker.DueAsync(now, default));
        await stage.NoteAsync("Plan", "x");
        now = DateTime.UtcNow;
        Assert.Empty(await worker.DueAsync(now, default));
        Assert.Single(await worker.DueAsync(now.AddSeconds(61), default));

        // somebody who writes on and on: after ten minutes anyway
        await stage.Db.Notes.ExecuteUpdateAsync(s => s.SetProperty(n => n.UpdateDate, now.AddMinutes(9.5)));
        Assert.Empty(await worker.DueAsync(now.AddMinutes(9.6), default));
        Assert.Single(await worker.DueAsync(now.AddMinutes(10.1), default));
        await stage.Connections.PauseAsync(1);
        Assert.Empty(await worker.DueAsync(now.AddMinutes(30), default));
    }

    /// <summary>
    /// Many changes made by chance (always the same ones), on a connection that breaks before or after a call did its work: in the end the Drive has exactly the notes, every
    /// link between them opens a file, nothing is there twice, and what belongs to somebody else is as it was.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Whatever_happens_the_Drive_ends_up_with_exactly_the_notes(int seed)
    {
        await using var stage = await Stage.CreateAsync();
        if (stage is null)
        {
            return;
        }

        var random = new Random(seed);
        T Any<T>(IReadOnlyList<T> from) => from[random.Next(from.Count)];
        string[] names = ["Plan", "plan", "A/B", "A:B", "Tone", "Ä b (1)", "CON", "50% #1", "x"];
        var root = stage.Drive.At("MatNote")!.Id;
        stage.Drive.Add(root, "Tone.md", "theirs");
        stage.Drive.Add(root, "x", "theirs too");
        for (var round = 0; round < 25; round++)
        {
            for (var step = 0; step < 4; step++)
            {
                stage.Fresh();
                var folders = await stage.Db.Folders.OrderBy(f => f.Id).ToListAsync();
                var notes = await stage.Db.Notes.OrderBy(n => n.Id).ToListAsync();
                long? folder = folders.Count > 0 && random.Next(3) > 0 ? Any(folders).Id : null;
                var text = string.Concat(Enumerable.Range(0, 3).Select(_ => notes.Count > 0 ? $"[l](note:{Any(notes).Id}) " : "t ")) + random.Next(1000);
                switch (random.Next(8))
                {
                    case 0 when folders.Count < 8:
                        await stage.FolderAsync(Any(names), folder);
                        break;
                    case 1 when folders.Count > 0:
                        Any(folders).Name = Any(names);
                        await stage.Db.SaveChangesAsync();
                        break;
                    case 2 when folders.Count > 1:
                        var moved = Any(folders);
                        if (folder != moved.Id && !FolderTree.SelfAndDescendants([.. folders.Select(f => new FolderRef(f.Id, f.ParentId))], moved.Id).Contains(folder ?? 0))
                        {
                            moved.ParentId = folder;
                            await stage.Db.SaveChangesAsync();
                        }

                        break;
                    case 3 when notes.Count > 0:
                        await stage.ChangeAsync(Any(notes).Id, n => (n.Title, n.FolderId) = (Any(names), folder));
                        break;
                    case 4 when notes.Count > 0:
                        await stage.ChangeAsync(Any(notes).Id, n => n.Content = text);
                        break;
                    case 5 when notes.Count > 6:
                        await stage.DeleteAsync(Any(notes).Id);
                        break;
                    default:
                        await stage.NoteAsync(Any(names), text, folder, random.Next(4) == 0 ? NoteType.PlainText : NoteType.Markdown);
                        break;
                }
            }

            stage.Drive.Fail = _ => random.Next(8) == 0 ? new DriveException(DriveFailure.Unreachable, "cut off") : null;
            await stage.SyncAsync();
            await stage.SyncAsync();
            stage.Drive.Fail = null;
            var connection = await stage.SyncAsync();
            Assert.Equal((DriveState.Active, DriveProblem.None), (connection!.State, connection.Problem));

            var files = stage.Drive.Files("MatNote");
            Assert.Equal(("theirs", "theirs too"), (files["Tone.md"], files["x"]));
            var all = await stage.Db.Notes.AsNoTracking().ToListAsync();
            var rows = await stage.Db.DriveFiles.AsNoTracking().Where(f => f.NoteId != null).ToDictionaryAsync(f => f.NoteId!.Value, f => f.ItemId);
            Assert.Equal(all.Count + 2, files.Count);
            string PathOf(long item) => stage.Drive.Nodes[item] is var n && n.ParentId == root ? n.Name : PathOf(n.ParentId!.Value) + "/" + n.Name;
            var notesByPath = all.ToDictionary(n => PathOf(rows[n.Id]), n => n.Id);
            foreach (var note in all)
            {
                var path = PathOf(rows[note.Id]);
                // read back as a note, the file is the note: its links name the same notes (those that are gone have an address)
                var back = NoteFileLinks.ToNote(note.Type, files[path], path, p => notesByPath.TryGetValue(p, out var id) ? id : null,
                    url => url.StartsWith(Address, StringComparison.Ordinal) ? long.Parse(url[Address.Length..]) : null);
                Assert.Equal(note.Content, back);
            }

            Assert.DoesNotContain(files.Keys, k => k.Contains("~matnote", StringComparison.Ordinal));
            var writes = stage.Drive.Writes;
            await stage.SyncAsync();
            Assert.Equal(writes, stage.Drive.Writes);
        }
    }

    [Theory]
    [InlineData("matcloud.info", "https://matcloud.info")]
    [InlineData(" http://nas:8080/drive/ ", "http://nas:8080/drive")]
    [InlineData("ftp://x", null)]
    [InlineData("https://user:pw@x", null)]
    [InlineData("https://x/?a=1", null)]
    [InlineData("", null)]
    public void An_address_is_a_web_address(string typed, string? address) => Assert.Equal(address, DriveSignIns.Normalize(typed));

    [Theory]
    [InlineData("169.254.169.254", true)]
    [InlineData("::ffff:169.254.169.254", true)]
    [InlineData("fe80::1", true)]
    [InlineData("192.168.1.5", false)]
    [InlineData("127.0.0.1", false)]
    public void Where_clouds_keep_their_secrets_is_never_asked(string address, bool refused) => Assert.Equal(refused, DriveSignIns.IsLinkLocal(IPAddress.Parse(address)));

    [Theory]
    [InlineData("MatNote", "MatNote")]
    [InlineData(" Documents / My notes/", "Documents|My notes")]
    [InlineData("a/../b", null)]
    [InlineData("a:b", null)]
    [InlineData(" / ", null)]
    public void A_folder_of_the_Drive_is_a_path_of_names(string typed, string? parts)
        => Assert.Equal(parts, DriveConnectionService.PathParts(typed) is { } p ? string.Join('|', p) : null);
}
