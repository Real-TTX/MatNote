using MatNote.Data;
using MatNote.Data.Migrations;
using MatNote.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace MatNote.Tests.Product;

/// <summary>
/// The shell's migration MoveToMatnote against a real PostgreSQL (MatDesign docs/PRODUCT-MODULES.md section 2, MatNote docs/CLOUD-MODULE.md 1.6): a database of
/// the old shape, with rows in every table, moves into the schema matnote with every row, id and reference, and the result is exactly the schema MatNote.Web's own
/// migrations make (what MatCloud will run); then it goes back. Needs <c>MATNOTE_TEST_DB</c> (a connection string whose user may create databases; CI starts a
/// PostgreSQL service, a computer a throwaway container on ve-docker-2). Without it the tests say so and pass, except in CI.
/// </summary>
public sealed class MigrationTests
{
    private const string BeforeTheMove = "20261023080938_NoteVersions";

    private static string? Server()
    {
        var value = Environment.GetEnvironmentVariable("MATNOTE_TEST_DB");
        Assert.False(string.IsNullOrEmpty(value) && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "CI must set MATNOTE_TEST_DB");
        return string.IsNullOrEmpty(value) ? null : value;
    }

    [Fact]
    public async Task The_move_gives_exactly_the_schema_of_MatNote_Web_and_keeps_every_row()
    {
        if (Server() is not { } server)
        {
            return;
        }

        await using var moved = await TempDatabase.CreateAsync(server);
        await using var fresh = await TempDatabase.CreateAsync(server);

        // the old shape (the shell's migrations before the move) with rows in every table
        await using (var shell = Shell(moved.ConnectionString))
        {
            await shell.GetService<IMigrator>().MigrateAsync(BeforeTheMove);
        }

        await SeedOldShapeAsync(moved.ConnectionString);
        var before = await CountsAsync(moved.ConnectionString, "public");

        // the move, then MatNote.Web's own migrations (nothing left to do), as the standalone MatNote starts
        await using (var shell = Shell(moved.ConnectionString))
        {
            await shell.Database.MigrateAsync();
        }

        await using (var notes = Notes(moved.ConnectionString))
        {
            Assert.Empty(await notes.Database.GetPendingMigrationsAsync());
            await notes.Database.MigrateAsync();
        }

        // MatNote.Web alone on an empty database (what MatCloud does)
        await using (var notes = Notes(fresh.ConnectionString))
        {
            await notes.Database.MigrateAsync();
        }

        Assert.Equal(await SchemaAsync(fresh.ConnectionString), await SchemaAsync(moved.ConnectionString));
        Assert.Equal(before, await CountsAsync(moved.ConnectionString, "matnote"));
        Assert.Equal(["BackupRun", "User", "UserSession", "__EFMigrationsHistory"], await TablesAsync(moved.ConnectionString, "public"));

        await using (var notes = Notes(moved.ConnectionString))
        {
            var people = await notes.People.OrderBy(p => p.Id).Select(p => new { p.Id, p.Username, p.DisplayName }).ToListAsync();
            Assert.Equal([new { Id = 1L, Username = "alex", DisplayName = "Alex" }, new { Id = 2L, Username = "bea", DisplayName = "Bea" }], people);
            var note = await notes.Notes.Include(n => n.Owner).Include(n => n.Folder).SingleAsync(n => n.Title == "Prompt");
            Assert.Equal("Alex", note.Owner!.DisplayName);
            Assert.Equal("Work", note.Folder!.Name);

            // the rules of who sees what work on the moved rows: Bea sees the folder shared with her
            var scope = await AccessService.LoadScopeAsync(notes, 2);
            Assert.Equal(Access.Read, scope.For(note));

            // new rows get the next ids of the moved identity sequences
            notes.Notes.Add(new Note { OwnerId = 1, Title = "After the move" });
            await notes.SaveChangesAsync();
            Assert.True(await notes.Notes.MaxAsync(n => n.Id) > 3);
        }

        // and back: the tables in public again, Person and the schema gone, the references to User again
        await using (var shell = Shell(moved.ConnectionString))
        {
            await shell.GetService<IMigrator>().MigrateAsync(BeforeTheMove);
        }

        Assert.Empty(await TablesAsync(moved.ConnectionString, "matnote"));
        var back = await CountsAsync(moved.ConnectionString, "public");
        Assert.Equal(before.Count, back.Count);
        Assert.Equal(before["Folder"], back["Folder"]);
        Assert.Equal(before["Note"] + 1, back["Note"]);
        Assert.Contains("FK_Note_User_OwnerId", await ConstraintsAsync(moved.ConnectionString, "public"));
    }

    [Fact]
    public async Task A_backup_from_before_the_move_restored_over_a_moved_database_wins()
    {
        if (Server() is not { } server)
        {
            return;
        }

        await using var db = await TempDatabase.CreateAsync(server);
        await using (var shell = Shell(db.ConnectionString))
        {
            await shell.Database.MigrateAsync();
        }

        await using (var notes = Notes(db.ConnectionString))
        {
            notes.People.Add(new Person { Id = 99, Username = "gone", DisplayName = "Gone" });
            await notes.SaveChangesAsync();
        }

        // what pg_restore --clean of an old backup leaves: every table of the old dump in public again (with its history, without the move), matnote still there
        await using var old = await TempDatabase.CreateAsync(server);
        await using (var shell = Shell(old.ConnectionString))
        {
            await shell.GetService<IMigrator>().MigrateAsync(BeforeTheMove);
        }

        await SeedOldShapeAsync(old.ConnectionString);
        await CopyOldTablesAsync(old.ConnectionString, db.ConnectionString);

        await using (var shell = Shell(db.ConnectionString))
        {
            await shell.Database.MigrateAsync();
        }

        await using (var notes = Notes(db.ConnectionString))
        {
            Assert.Equal([1L, 2L], await notes.People.OrderBy(p => p.Id).Select(p => p.Id).ToListAsync());
            Assert.Equal(3, await notes.Notes.IgnoreQueryFilters().CountAsync());
        }
    }

    private static AppDbContext Shell(string connection) => new((DbContextOptions<AppDbContext>)AppDbContext.Use(new DbContextOptionsBuilder<AppDbContext>(), connection).Options);

    private static NoteDb Notes(string connection)
        => new((DbContextOptions<NoteDb>)NoteDb.Use(new DbContextOptionsBuilder<NoteDb>(), connection).Options);

    /// <summary>Rows of the old shape in every table that moves, with references between them (as a real MatNote has them).</summary>
    private static async Task SeedOldShapeAsync(string connection)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        await Execute(c, """
            INSERT INTO "User" ("Id","Username","DisplayName","PasswordHash","Role","IsActive","MustChangePassword","TotpEnabled","TotpLastStep","FailedLogins","Theme","Scheme","CreateDate","UpdateDate","UpdateState")
              VALUES (1,'alex','Alex','x',1,true,false,false,0,0,'system','standard',now(),now(),1),
                     (2,'bea','Bea','x',2,true,false,false,0,0,'system','standard',now(),now(),1);
            SELECT setval(pg_get_serial_sequence('"User"','Id'), 2);
            INSERT INTO "Folder" ("OwnerId","Name","CreateDate","UpdateDate","UpdateState") VALUES (1,'Work',now(),now(),1);
            INSERT INTO "Note" ("OwnerId","FolderId","Title","Type","Content","SearchText","IsFavorite","FileSize","CreateDate","UpdateDate","UpdateState")
              VALUES (1,1,'Prompt',0,'<p>Hi <a class="mn-note-link" data-note-id="2" href="/Notes/View?id=2">Other</a></p>','Hi Other',true,0,now(),now(),1),
                     (1,NULL,'Other',2,'# Other','Other',false,0,now(),now(),1),
                     (2,NULL,'Paper',5,'','',false,3,now(),now(),0);
            INSERT INTO "NoteFile" ("NoteId","Data","Sha256","CreateDate","UpdateDate") VALUES (3,'\x010203','abc',now(),now());
            INSERT INTO "NoteAttachment" ("NoteId","FileName","ContentType","Size","CreateDate","UpdateDate") VALUES (1,'a.txt','text/plain',1,now(),now());
            INSERT INTO "NoteAttachmentFile" ("AttachmentId","Data","Sha256","CreateDate","UpdateDate") VALUES (1,'\x41','def',now(),now());
            INSERT INTO "NoteVersion" ("NoteId","Title","Content","Kind","AuthorId","StateDate","Size","CreateDate","UpdateDate") VALUES (1,'Prompt','<p>old</p>',0,1,now(),10,now(),now());
            INSERT INTO "Tag" ("OwnerId","Name","CreateDate","UpdateDate","UpdateState") VALUES (1,'ai',now(),now(),1);
            INSERT INTO "NoteTag" ("NoteId","TagId","CreateDate","UpdateDate") VALUES (1,1,now(),now());
            INSERT INTO "NoteLink" ("SourceNoteId","TargetNoteId","CreateDate","UpdateDate") VALUES (1,2,now(),now());
            INSERT INTO "Share" ("Token","Kind","OwnerId","FolderId","SharedWithUserId","Permission","AllowExport","ViewCount","CreateDate","UpdateDate","UpdateState")
              VALUES (gen_random_uuid(),0,1,1,2,0,true,0,now(),now(),1),
                     (gen_random_uuid(),1,1,NULL,NULL,0,true,4,now(),now(),1);
            UPDATE "Share" SET "NoteId" = 2 WHERE "Kind" = 1;
            """);
    }

    /// <summary>Copies the old shape's tables (users and the note tables, with their history) into another database, as pg_restore of an old backup does.</summary>
    private static async Task CopyOldTablesAsync(string from, string to)
    {
        string[] tables = ["__EFMigrationsHistory", "User", "UserSession", "BackupRun", "Folder", "Note", "NoteFile", "NoteAttachment", "NoteAttachmentFile", "NoteVersion", "Tag", "NoteTag", "NoteLink", "Share"];
        await using var target = new NpgsqlConnection(to);
        await target.OpenAsync();
        await Execute(target, """CREATE EXTENSION IF NOT EXISTS dblink""");
        var source = new NpgsqlConnectionStringBuilder(from);
        // the target gets the old tables by the shell's own migrations into a schema of their own, then the rows, then they take public's place
        await Execute(target, "CREATE SCHEMA restored");
        await using (var shell = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(to + ";Search Path=restored", o => o.MigrationsHistoryTable("__EFMigrationsHistory", "restored")).Options))
        {
            await shell.GetService<IMigrator>().MigrateAsync(BeforeTheMove);
        }

        await Execute(target, """DROP TABLE public."UserSession", public."User", public."BackupRun", public."__EFMigrationsHistory" CASCADE""");
        foreach (var table in tables)
        {
            if (table == "__EFMigrationsHistory")
            {
                // the migrations above wrote the same history as the old backup has
                await Execute(target, $"""ALTER TABLE restored."{table}" SET SCHEMA public""");
                continue;
            }

            await Execute(target, $"""INSERT INTO restored."{table}" SELECT * FROM dblink('host={source.Host} port={source.Port} dbname={source.Database} user={source.Username} password={source.Password}', 'SELECT * FROM public."{table}"') AS t({await ColumnListAsync(target, "restored", table)})""");
            await Execute(target, $"""ALTER TABLE restored."{table}" SET SCHEMA public""");
        }
    }

    private static async Task<string> ColumnListAsync(NpgsqlConnection c, string schema, string table)
    {
        var parts = new List<string>();
        await using var cmd = new NpgsqlCommand("SELECT column_name, format_type(a.atttypid, a.atttypmod) FROM information_schema.columns ic JOIN pg_attribute a ON a.attrelid = format('%I.%I', ic.table_schema, ic.table_name)::regclass AND a.attname = ic.column_name WHERE table_schema = @s AND table_name = @t ORDER BY ordinal_position", c);
        cmd.Parameters.AddWithValue("s", schema);
        cmd.Parameters.AddWithValue("t", table);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            parts.Add($"\"{r.GetString(0)}\" {r.GetString(1)}");
        }

        return string.Join(", ", parts);
    }

    private static async Task<Dictionary<string, long>> CountsAsync(string connection, string schema)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        var counts = new Dictionary<string, long>();
        foreach (var table in new[] { "Folder", "Note", "NoteFile", "NoteAttachment", "NoteAttachmentFile", "NoteVersion", "Tag", "NoteTag", "NoteLink", "Share" })
        {
            await using var cmd = new NpgsqlCommand($"""SELECT count(*) FROM {schema}."{table}" """, c);
            counts[table] = (long)(await cmd.ExecuteScalarAsync())!;
        }

        return counts;
    }

    private static async Task<List<string>> TablesAsync(string connection, string schema)
        => await ListAsync(connection, "SELECT table_name FROM information_schema.tables WHERE table_schema = @s ORDER BY table_name COLLATE \"C\"", schema);

    private static async Task<List<string>> ConstraintsAsync(string connection, string schema)
        => await ListAsync(connection, "SELECT conname FROM pg_constraint WHERE connamespace = @s::regnamespace ORDER BY conname", schema);

    /// <summary>The schema matnote as text: columns (type, null, default, identity), constraints (definition) and indexes (definition), sorted.</summary>
    private static async Task<List<string>> SchemaAsync(string connection)
    {
        var columns = await ListAsync(connection, """
            SELECT table_name || '.' || column_name || ' ' || data_type || coalesce('(' || character_maximum_length || ')', '') || ' null=' || is_nullable
                   || ' identity=' || is_identity || coalesce(' ' || identity_generation, '') || ' default=' || coalesce(column_default, '')
            FROM information_schema.columns WHERE table_schema = @s ORDER BY 1
            """, "matnote");
        var constraints = await ListAsync(connection, """
            SELECT conrelid::regclass::text || ' ' || conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint WHERE connamespace = @s::regnamespace ORDER BY 1
            """, "matnote");
        var indexes = await ListAsync(connection, "SELECT indexdef FROM pg_indexes WHERE schemaname = @s ORDER BY 1", "matnote");
        return [.. columns, .. constraints, .. indexes];
    }

    private static async Task<List<string>> ListAsync(string connection, string sql, string schema)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        cmd.Parameters.AddWithValue("s", schema);
        var list = new List<string>();
        try
        {
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                list.Add(r.GetString(0));
            }
        }
        catch (PostgresException e) when (e.SqlState == "3F000")
        {
            // no such schema
        }

        return list;
    }

    private static async Task Execute(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>A database of its own for one test, dropped afterwards.</summary>
    private sealed class TempDatabase : IAsyncDisposable
    {
        private readonly string _server;
        private readonly string _name;

        private TempDatabase(string server, string name)
        {
            _server = server;
            _name = name;
            ConnectionString = new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;
        }

        public string ConnectionString { get; }

        public static async Task<TempDatabase> CreateAsync(string server)
        {
            var name = "mn_test_" + Guid.NewGuid().ToString("N")[..12];
            await using var c = new NpgsqlConnection(server);
            await c.OpenAsync();
            await Execute(c, $"CREATE DATABASE {name}");
            return new TempDatabase(server, name);
        }

        public async ValueTask DisposeAsync()
        {
            await using var c = new NpgsqlConnection(_server);
            await c.OpenAsync();
            await Execute(c, $"DROP DATABASE IF EXISTS {_name} WITH (FORCE)");
        }
    }
}
