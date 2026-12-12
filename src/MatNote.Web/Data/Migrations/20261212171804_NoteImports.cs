using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MatNote.Data.Migrations
{
    /// <inheritdoc />
    public partial class NoteImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LegacyId",
                schema: "matnote",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PersonId = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OldKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NewId = table.Column<long>(type: "bigint", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyId", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NoteImport",
                schema: "matnote",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PersonId = table.Column<long>(type: "bigint", nullable: false),
                    Source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Notes = table.Column<int>(type: "integer", nullable: false),
                    Folders = table.Column<int>(type: "integer", nullable: false),
                    Protected = table.Column<int>(type: "integer", nullable: false),
                    Skipped = table.Column<int>(type: "integer", nullable: false),
                    Cut = table.Column<int>(type: "integer", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NoteImport", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyId_CreateDate",
                schema: "matnote",
                table: "LegacyId",
                column: "CreateDate");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyId_PersonId_Kind_OldKey",
                schema: "matnote",
                table: "LegacyId",
                columns: new[] { "PersonId", "Kind", "OldKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NoteImport_PersonId_Source",
                schema: "matnote",
                table: "NoteImport",
                columns: new[] { "PersonId", "Source" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LegacyId",
                schema: "matnote");

            migrationBuilder.DropTable(
                name: "NoteImport",
                schema: "matnote");
        }
    }
}
