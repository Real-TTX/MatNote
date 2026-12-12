using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MatNote.Data;

/// <summary>Lets <c>dotnet ef migrations add</c> create MatNote's context without a host (no database needs to be running).</summary>
public sealed class NoteDbDesignTimeFactory : IDesignTimeDbContextFactory<NoteDb>
{
    public NoteDb CreateDbContext(string[] args)
        => new(NoteDb.Use(new DbContextOptionsBuilder<NoteDb>(), "Host=localhost;Database=matnote;Username=matnote;Password=design-time").Options as DbContextOptions<NoteDb>
            ?? throw new InvalidOperationException());
}
