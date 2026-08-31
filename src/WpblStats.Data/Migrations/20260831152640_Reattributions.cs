using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class Reattributions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Explicit default, as on QuarantineReasons above it: the scaffolded AddColumn
            // has none, and a NOT NULL column with no default cannot be added to a table
            // that already holds games.
            migrationBuilder.AddColumn<List<string>>(
                name: "Reattributions",
                table: "Games",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Reattributions",
                table: "Games");
        }
    }
}
