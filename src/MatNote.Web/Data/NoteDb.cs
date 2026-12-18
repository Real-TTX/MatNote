using System.Data.Common;
using MatNote.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MatNote.Data;

/// <summary>
/// MatNote's data (PostgreSQL, schema <c>matnote</c>, its own migration history <c>matnote.__EFMigrationsHistory</c>): the people, folders, notes and everything
/// that belongs to them. The host's accounts are not here (MatDesign docs/PRODUCT-MODULES.md section 2): a person is the host's account id. Tables are PascalCase
/// and singular, the key is always <c>Id</c> (BIGINT), every record has CreateDate, CreateUserId, UpdateDate and UpdateUserId (filled in
/// <see cref="SaveChangesAsync(bool, CancellationToken)"/> with the person who acts), and a record with an <c>UpdateState</c> is deleted softly
/// (0 = deleted, 1 = created, 2 = updated).
/// </summary>
public sealed class NoteDb(DbContextOptions<NoteDb> options, INoteHost? host = null, Services.NoteSignals? signals = null) : DbContext(options)
{
    public const string Schema = "matnote";

    // whose live list is told once the transaction of these saves is committed (a list that reloads before would not see them)
    private readonly List<long> _pending = [];

    public DbSet<Person> People => Set<Person>();

    public DbSet<Folder> Folders => Set<Folder>();

    public DbSet<Note> Notes => Set<Note>();

    public DbSet<NoteFile> NoteFiles => Set<NoteFile>();

    public DbSet<NoteAttachment> NoteAttachments => Set<NoteAttachment>();

    public DbSet<NoteAttachmentFile> NoteAttachmentFiles => Set<NoteAttachmentFile>();

    public DbSet<NoteVersion> NoteVersions => Set<NoteVersion>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<NoteTag> NoteTags => Set<NoteTag>();

    public DbSet<NoteLink> NoteLinks => Set<NoteLink>();

    public DbSet<Share> Shares => Set<Share>();

    public DbSet<NoteImport> NoteImports => Set<NoteImport>();

    public DbSet<LegacyId> LegacyIds => Set<LegacyId>();

    public DbSet<DriveConnection> DriveConnections => Set<DriveConnection>();

    public DbSet<DriveFile> DriveFiles => Set<DriveFile>();

    /// <summary>The options of MatNote's context on the host's PostgreSQL: the history of its migrations is in its own schema.</summary>
    public static DbContextOptionsBuilder Use(DbContextOptionsBuilder options, string connectionString)
        => options.UseNpgsql(connectionString, o => o.MigrationsHistoryTable("__EFMigrationsHistory", Schema));

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.AddInterceptors(CommitSignals.Instance);

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema(Schema);

        b.Entity<Person>(e =>
        {
            e.ToTable("Person");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Username).HasMaxLength(254);
            e.Property(x => x.DisplayName).HasMaxLength(120);
        });

        b.Entity<Folder>(e =>
        {
            e.ToTable("Folder");
            e.HasIndex(x => new { x.OwnerId, x.ParentId });
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Color).HasMaxLength(7);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<Note>(e =>
        {
            e.ToTable("Note");
            e.HasIndex(x => new { x.OwnerId, x.FolderId });
            e.HasIndex(x => x.UpdateDate);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Folder).WithMany().HasForeignKey(x => x.FolderId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Title).HasMaxLength(250);
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.ContentType).HasMaxLength(150);
            e.Property(x => x.UpdateSource).HasMaxLength(100);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<NoteFile>(e =>
        {
            e.ToTable("NoteFile");
            e.HasIndex(x => x.NoteId).IsUnique();
            e.HasOne(x => x.Note).WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Sha256).HasMaxLength(64);
        });

        b.Entity<NoteVersion>(e =>
        {
            e.ToTable("NoteVersion");
            e.HasIndex(x => new { x.NoteId, x.StateDate });
            e.HasOne(x => x.Note).WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Title).HasMaxLength(250);
            e.Property(x => x.Label).HasMaxLength(120);
        });

        b.Entity<NoteAttachment>(e =>
        {
            e.ToTable("NoteAttachment");
            e.HasIndex(x => x.NoteId);
            e.HasOne(x => x.Note).WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.ContentType).HasMaxLength(150);
        });

        b.Entity<NoteAttachmentFile>(e =>
        {
            e.ToTable("NoteAttachmentFile");
            e.HasIndex(x => x.AttachmentId).IsUnique();
            e.HasOne(x => x.Attachment).WithMany().HasForeignKey(x => x.AttachmentId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Sha256).HasMaxLength(64);
        });

        b.Entity<Tag>(e =>
        {
            e.ToTable("Tag");
            e.HasIndex(x => new { x.OwnerId, x.Name }).IsUnique().HasFilter("\"UpdateState\" <> 0");
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Color).HasMaxLength(7);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<NoteTag>(e =>
        {
            e.ToTable("NoteTag");
            e.HasIndex(x => new { x.NoteId, x.TagId }).IsUnique();
            e.HasOne(x => x.Note).WithMany(n => n.Tags).HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Tag).WithMany().HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<NoteLink>(e =>
        {
            e.ToTable("NoteLink");
            e.HasIndex(x => new { x.SourceNoteId, x.TargetNoteId }).IsUnique();
            e.HasIndex(x => x.TargetNoteId);
        });

        b.Entity<Share>(e =>
        {
            e.ToTable("Share");
            e.HasIndex(x => x.Token).IsUnique();
            e.HasIndex(x => x.SharedWithUserId);
            e.HasIndex(x => x.OwnerId);
            e.HasOne(x => x.Note).WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Folder).WithMany().HasForeignKey(x => x.FolderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.SharedWithUser).WithMany().HasForeignKey(x => x.SharedWithUserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Label).HasMaxLength(120);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<NoteImport>(e =>
        {
            e.ToTable("NoteImport");
            e.HasIndex(x => new { x.PersonId, x.Source }).IsUnique();
            e.Property(x => x.Source).HasMaxLength(64);
        });

        b.Entity<LegacyId>(e =>
        {
            e.ToTable("LegacyId");
            e.HasIndex(x => new { x.PersonId, x.Kind, x.OldKey }).IsUnique();
            e.HasIndex(x => x.CreateDate);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.OldKey).HasMaxLength(200);
        });

        b.Entity<DriveConnection>(e =>
        {
            e.ToTable("DriveConnection");
            // no reference to Person: a backup from before this table must still restore (pg_restore --clean drops Person while this stands)
            e.HasIndex(x => x.PersonId).IsUnique();
            e.Property(x => x.Server).HasMaxLength(300);
            e.Property(x => x.Account).HasMaxLength(254);
            e.Property(x => x.DeviceName).HasMaxLength(100);
            e.Property(x => x.RootPath).HasMaxLength(1000);
            e.Property(x => x.NoteAddress).HasMaxLength(400);
            e.Property(x => x.Cursor).HasMaxLength(100);
        });

        b.Entity<DriveFile>(e =>
        {
            e.ToTable("DriveFile");
            e.HasIndex(x => new { x.ConnectionId, x.NoteId }).IsUnique().HasFilter("\"NoteId\" IS NOT NULL");
            e.HasIndex(x => new { x.ConnectionId, x.FolderId }).IsUnique().HasFilter("\"FolderId\" IS NOT NULL");
            e.HasIndex(x => new { x.ConnectionId, x.ItemId }).IsUnique();
            e.HasOne(x => x.Connection).WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(255);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.LinkStamp).HasMaxLength(64);
            e.Property(x => x.Title).HasMaxLength(250);
            e.Property(x => x.NoteHash).HasMaxLength(64);
            e.Property(x => x.PendingSha256).HasMaxLength(64);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var touched = Before();
        var count = base.SaveChanges(acceptAllChangesOnSuccess);
        Signal(touched);
        return count;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var touched = Before();
        var count = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        Signal(touched);
        return count;
    }

    /// <summary>Tells the live lists now, or after the commit of the transaction the saves are in.</summary>
    private void Signal(List<long> touched)
    {
        if (Database.CurrentTransaction is null)
        {
            signals?.Changed(touched);
        }
        else
        {
            _pending.AddRange(touched);
        }
    }

    private void Committed(bool done)
    {
        if (done)
        {
            signals?.Changed(_pending);
        }

        _pending.Clear();
    }

    /// <summary>Tells the live lists after a commit (and forgets after a rollback).</summary>
    private sealed class CommitSignals : DbTransactionInterceptor
    {
        public static readonly CommitSignals Instance = new();

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => (eventData.Context as NoteDb)?.Committed(true);

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            (eventData.Context as NoteDb)?.Committed(true);
            return Task.CompletedTask;
        }

        public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => (eventData.Context as NoteDb)?.Committed(false);

        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            (eventData.Context as NoteDb)?.Committed(false);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// The audit columns, where a note was written (the device of the API for apps, or a browser), and whose live list is to be told: the owners of the notes,
    /// folders and tags that change, and the people a changed share names.
    /// </summary>
    private List<long> Before()
    {
        var actor = host?.Actor ?? ActingPerson.Current;
        Audit.Stamp(ChangeTracker, actor?.PersonId);
        var touched = new List<long>();
        foreach (var entry in ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            switch (entry.Entity)
            {
                case Note note:
                    // what was written (a new note, its title, its text, its file), not a favourite or a move
                    if (entry.State == EntityState.Added || (entry.State == EntityState.Modified
                        && (entry.Property(nameof(Note.Title)).IsModified || entry.Property(nameof(Note.Content)).IsModified || entry.Property(nameof(Note.FileSize)).IsModified)))
                    {
                        note.UpdateSource = actor?.Channel == NoteChannel.Device ? actor.DeviceName : null;
                    }

                    touched.Add(note.OwnerId);
                    break;
                case Folder folder:
                    touched.Add(folder.OwnerId);
                    break;
                case Share share:
                    touched.Add(share.OwnerId);
                    if (share.SharedWithUserId is { } with)
                    {
                        touched.Add(with);
                    }

                    break;
            }
        }

        return touched;
    }
}
