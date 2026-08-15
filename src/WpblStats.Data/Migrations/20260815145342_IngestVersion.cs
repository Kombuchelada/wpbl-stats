using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class IngestVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Rows that predate the column are stamped with the version current when it
            // was added, not the scaffolded zero: they were written by code that agrees
            // with it, and zero would replay the entire archive on this deploy for nothing
            // (issue #72).
            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "IngestedSnapshots",
                type: "integer",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Version",
                table: "IngestedSnapshots");
        }
    }
}
