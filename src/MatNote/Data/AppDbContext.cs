using MatNote.Services;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Data;

/// <summary>
/// The standalone shell's data (PostgreSQL, schema <c>public</c>): the accounts, their sessions and the runs of the backups. MatNote's notes are in MatNote.Web's own
/// context (<see cref="NoteDb"/>, schema <c>matnote</c>; MatDesign docs/PRODUCT-MODULES.md section 2). Tables are PascalCase and singular, the key is always <c>Id</c>
/// (BIGINT), every record has the audit columns (<see cref="Audit"/>), and a record with an <c>UpdateState</c> is deleted softly.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options, CurrentUser? current = null) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<UserSession> Sessions => Set<UserSession>();

    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();

    public DbSet<AppDevice> AppDevices => Set<AppDevice>();

    public DbSet<AppDeviceCode> AppDeviceCodes => Set<AppDeviceCode>();

    /// <summary>
    /// The options of the shell's context. Its history is named with its schema: the database user of the stacks is called <c>matnote</c>, so the default
    /// <c>search_path</c> (<c>"$user", public</c>) would find MatNote.Web's <c>matnote."__EFMigrationsHistory"</c> first once that schema exists.
    /// </summary>
    public static DbContextOptionsBuilder Use(DbContextOptionsBuilder options, string connectionString)
        => options.UseNpgsql(connectionString, o => o.MigrationsHistoryTable("__EFMigrationsHistory", "public"));

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.ToTable("User");
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.Username).HasMaxLength(64);
            e.Property(x => x.DisplayName).HasMaxLength(120);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.Theme).HasMaxLength(10);
            e.Property(x => x.Scheme).HasMaxLength(10);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<UserSession>(e =>
        {
            e.ToTable("UserSession");
            e.HasIndex(x => x.Token).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.UserAgent).HasMaxLength(300);
            e.Property(x => x.IpAddress).HasMaxLength(64);
        });

        b.Entity<BackupRun>(e =>
        {
            e.ToTable("BackupRun");
            e.HasIndex(x => x.StartDate);
            e.Property(x => x.ScheduleId).HasMaxLength(64);
            e.Property(x => x.ScheduleName).HasMaxLength(120);
            e.Property(x => x.TargetName).HasMaxLength(120);
            e.Property(x => x.Trigger).HasMaxLength(16);
            e.Property(x => x.FileName).HasMaxLength(260);
        });

        // The devices of the API for apps: named with their schema (the user "matnote" finds the schema matnote first, see Use), and without a foreign key to User –
        // a backup from before them must still restore (pg_restore --clean drops "User", which a key of a table outside the dump would forbid); a restore
        // disconnects every app (RestoreService), the deletion of an account its apps (AppDeviceService.RevokeAllAsync).
        b.Entity<AppDevice>(e =>
        {
            e.ToTable("AppDevice", "public");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Client).HasMaxLength(40);
            e.Property(x => x.DeviceName).HasMaxLength(120);
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.LastIpAddress).HasMaxLength(64);
        });

        b.Entity<AppDeviceCode>(e =>
        {
            e.ToTable("AppDeviceCode", "public");
            e.HasIndex(x => x.DeviceCodeHash).IsUnique();
            e.HasIndex(x => x.UserCode);
            e.HasIndex(x => x.UserId);
            e.Property(x => x.DeviceCodeHash).HasMaxLength(64);
            e.Property(x => x.UserCode).HasMaxLength(9);
            e.Property(x => x.Client).HasMaxLength(40);
            e.Property(x => x.DeviceName).HasMaxLength(120);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Audit.Stamp(ChangeTracker, current?.Id);
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Audit.Stamp(ChangeTracker, current?.Id);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }
}
