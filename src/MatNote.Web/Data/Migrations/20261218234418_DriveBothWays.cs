using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatNote.Data.Migrations
{
    /// <summary>
    /// What the sync with a Drive needs to take changes back (docs/DRIVE.md step 3): both sides of the last sync per file, the answers of the person, the cursor of the Drive's
    /// feed. By hand with IF NOT EXISTS, for the same reason as <see cref="DriveConnections"/>; rows from before get their values at the next sync.
    /// </summary>
    public partial class DriveBothWays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE matnote."DriveConnection"
                    ADD COLUMN IF NOT EXISTS "AllowNoteRemovals" boolean NOT NULL DEFAULT FALSE,
                    ADD COLUMN IF NOT EXISTS "RemakeFiles" boolean NOT NULL DEFAULT FALSE,
                    ADD COLUMN IF NOT EXISTS "AllowArrivals" boolean NOT NULL DEFAULT FALSE,
                    ADD COLUMN IF NOT EXISTS "Cursor" character varying(100) NOT NULL DEFAULT '';
                ALTER TABLE matnote."DriveFile"
                    ADD COLUMN IF NOT EXISTS "ParentItemId" bigint NOT NULL DEFAULT 0,
                    ADD COLUMN IF NOT EXISTS "Title" character varying(250) NOT NULL DEFAULT '',
                    ADD COLUMN IF NOT EXISTS "NoteHash" character varying(64) NOT NULL DEFAULT '',
                    ADD COLUMN IF NOT EXISTS "PendingSha256" character varying(64) NOT NULL DEFAULT '',
                    ADD COLUMN IF NOT EXISTS "IsGone" boolean NOT NULL DEFAULT FALSE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE matnote."DriveConnection" DROP COLUMN IF EXISTS "AllowNoteRemovals", DROP COLUMN IF EXISTS "RemakeFiles", DROP COLUMN IF EXISTS "AllowArrivals", DROP COLUMN IF EXISTS "Cursor";
                ALTER TABLE matnote."DriveFile" DROP COLUMN IF EXISTS "ParentItemId", DROP COLUMN IF EXISTS "Title", DROP COLUMN IF EXISTS "NoteHash", DROP COLUMN IF EXISTS "PendingSha256", DROP COLUMN IF EXISTS "IsGone";
                """);
        }
    }
}
