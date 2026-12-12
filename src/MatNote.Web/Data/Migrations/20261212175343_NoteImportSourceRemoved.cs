using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatNote.Data.Migrations
{
    /// <inheritdoc />
    public partial class NoteImportSourceRemoved : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "SourceRemovedDate",
                schema: "matnote",
                table: "NoteImport",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SourceRemovedDate",
                schema: "matnote",
                table: "NoteImport");
        }
    }
}
