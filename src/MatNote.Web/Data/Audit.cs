using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace MatNote.Data;

/// <summary>The audit columns of every record and the soft delete, the same for MatNote's context and the standalone shell's.</summary>
public static class Audit
{
    /// <summary>Fills CreateDate/CreateUserId/UpdateDate/UpdateUserId, and turns the delete of a soft record into UpdateState 0.</summary>
    public static void Stamp(ChangeTracker tracker, long? user)
    {
        var now = DateTime.UtcNow;
        foreach (var entry in tracker.Entries<Entity>().ToList())
        {
            var entity = entry.Entity;
            if (entry.State == EntityState.Deleted && entity is SoftEntity soft)
            {
                entry.State = EntityState.Modified;
                soft.UpdateState = SoftEntity.Deleted;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    if (entity.CreateDate == default)
                    {
                        entity.CreateDate = now;
                    }

                    entity.CreateUserId ??= user;
                    entity.UpdateDate = now;
                    entity.UpdateUserId = user;
                    break;
                case EntityState.Modified:
                    entity.UpdateDate = now;
                    entity.UpdateUserId = user;
                    if (entity is SoftEntity { UpdateState: not SoftEntity.Deleted } updated)
                    {
                        updated.UpdateState = SoftEntity.Updated;
                    }

                    break;
            }
        }
    }
}
