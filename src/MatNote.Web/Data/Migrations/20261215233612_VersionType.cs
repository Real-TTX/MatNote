using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatNote.Data.Migrations
{
    /// <inheritdoc />
    public partial class VersionType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Type",
                schema: "matnote",
                table: "NoteVersion",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Type",
                schema: "matnote",
                table: "NoteVersion");
        }
    }
}
