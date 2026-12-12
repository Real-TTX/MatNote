using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatNote.Data.Migrations
{
    /// <summary>
    /// MatNote's tables move into the schema <c>matnote</c> of MatNote.Web (MatDesign docs/PRODUCT-MODULES.md section 2, MatNote docs/CLOUD-MODULE.md 1.6), so the
    /// standalone MatNote and every other host run the same migrations of MatNote.Web. <c>SET SCHEMA</c> keeps every row, id, identity sequence and index;
    /// <c>matnote."Person"</c> is made from <c>User</c> (same ids, user name and display name), the references to a person point to it, and MatNote.Web's history
    /// starts with its <c>Initial</c> done. The accounts, sessions and backup runs stay in <c>public</c>.
    /// A database restored from a backup made before this migration has its old tables in <c>public</c> again while <c>matnote</c> still holds the newer ones:
    /// the restored tables are the truth, so a <c>matnote</c> that has MatNote's tables already is dropped first.
    /// Going back (<see cref="Down"/>) needs MatNote.Web's own migrations after <c>Initial</c> taken back first.
    /// </summary>
    public partial class MoveToMatnote : Migration
    {
        private static readonly string[] Tables =
            ["Folder", "Note", "NoteFile", "NoteAttachment", "NoteAttachmentFile", "NoteVersion", "Tag", "NoteTag", "NoteLink", "Share"];

        /// <summary>MatNote.Web's first migration, marked as done in its own history.</summary>
        public const string ProductInitial = "20261212163859_Initial";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'matnote' AND table_name = 'Note') THEN
                        DROP SCHEMA matnote CASCADE;
                    END IF;
                END $$;
                """);
            migrationBuilder.EnsureSchema(name: "matnote");

            migrationBuilder.Sql("""
                CREATE TABLE matnote."Person" (
                    "Id" bigint NOT NULL,
                    "Username" character varying(254) NOT NULL,
                    "DisplayName" character varying(120) NOT NULL,
                    "CreateDate" timestamp with time zone NOT NULL,
                    "CreateUserId" bigint NULL,
                    "UpdateDate" timestamp with time zone NOT NULL,
                    "UpdateUserId" bigint NULL,
                    CONSTRAINT "PK_Person" PRIMARY KEY ("Id"));
                INSERT INTO matnote."Person" ("Id", "Username", "DisplayName", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId")
                    SELECT "Id", "Username", "DisplayName", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId" FROM public."User";
                """);

            migrationBuilder.DropForeignKey(name: "FK_Folder_User_OwnerId", table: "Folder");
            migrationBuilder.DropForeignKey(name: "FK_Note_User_OwnerId", table: "Note");
            migrationBuilder.DropForeignKey(name: "FK_Share_User_SharedWithUserId", table: "Share");

            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"""ALTER TABLE public."{table}" SET SCHEMA matnote;""");
            }

            migrationBuilder.AddForeignKey(
                name: "FK_Folder_Person_OwnerId", schema: "matnote", table: "Folder", column: "OwnerId",
                principalSchema: "matnote", principalTable: "Person", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(
                name: "FK_Note_Person_OwnerId", schema: "matnote", table: "Note", column: "OwnerId",
                principalSchema: "matnote", principalTable: "Person", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(
                name: "FK_Share_Person_SharedWithUserId", schema: "matnote", table: "Share", column: "SharedWithUserId",
                principalSchema: "matnote", principalTable: "Person", principalColumn: "Id", onDelete: ReferentialAction.Cascade);

            migrationBuilder.Sql($"""
                CREATE TABLE matnote."__EFMigrationsHistory" (
                    "MigrationId" character varying(150) NOT NULL,
                    "ProductVersion" character varying(32) NOT NULL,
                    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId"));
                INSERT INTO matnote."__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('{ProductInitial}', '10.0.16');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: "FK_Folder_Person_OwnerId", schema: "matnote", table: "Folder");
            migrationBuilder.DropForeignKey(name: "FK_Note_Person_OwnerId", schema: "matnote", table: "Note");
            migrationBuilder.DropForeignKey(name: "FK_Share_Person_SharedWithUserId", schema: "matnote", table: "Share");

            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"""ALTER TABLE matnote."{table}" SET SCHEMA public;""");
            }

            migrationBuilder.AddForeignKey(
                name: "FK_Folder_User_OwnerId", table: "Folder", column: "OwnerId",
                principalTable: "User", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(
                name: "FK_Note_User_OwnerId", table: "Note", column: "OwnerId",
                principalTable: "User", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(
                name: "FK_Share_User_SharedWithUserId", table: "Share", column: "SharedWithUserId",
                principalTable: "User", principalColumn: "Id", onDelete: ReferentialAction.Cascade);

            migrationBuilder.Sql("""
                DROP TABLE matnote."Person";
                DROP TABLE matnote."__EFMigrationsHistory";
                DROP SCHEMA IF EXISTS matnote;
                """);
        }
    }
}
