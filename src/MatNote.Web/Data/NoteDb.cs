using MatNote.Hosting;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Data;

/// <summary>
/// MatNote's data (PostgreSQL, schema <c>matnote</c>, its own migration history <c>matnote.__EFMigrationsHistory</c>): the people, folders, notes and everything
/// that belongs to them. The host's accounts are not here (MatDesign docs/PRODUCT-MODULES.md section 2): a person is the host's account id. Tables are PascalCase
/// and singular, the key is always <c>Id</c> (BIGINT), every record has CreateDate, CreateUserId, UpdateDate and UpdateUserId (filled in
/// <see cref="SaveChangesAsync(bool, CancellationToken)"/> with the person who acts), and a record with an <c>UpdateState</c> is deleted softly
/// (0 = deleted, 1 = created, 2 = updated).
/// </summary>
public sealed class NoteDb(DbContextOptions<NoteDb> options, INoteHost? host = null) : DbContext(options)
{
    public const string Schema = "matnote";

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

    /// <summary>The options of MatNote's context on the host's PostgreSQL: the history of its migrations is in its own schema.</summary>
    public static DbContextOptionsBuilder Use(DbContextOptionsBuilder options, string connectionString)
        => options.UseNpgsql(connectionString, o => o.MigrationsHistoryTable("__EFMigrationsHistory", Schema));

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
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Audit.Stamp(ChangeTracker, host?.Actor?.PersonId);
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Audit.Stamp(ChangeTracker, host?.Actor?.PersonId);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }
}
