using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatNote.Data.Migrations
{
    /// <inheritdoc />
    public partial class NoteSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "UpdateSource",
                schema: "matnote",
                table: "Note",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UpdateSource",
                schema: "matnote",
                table: "Note");
        }
    }
}
