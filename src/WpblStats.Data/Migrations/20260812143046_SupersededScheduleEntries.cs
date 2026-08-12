using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class SupersededScheduleEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsLeagueConfirmed",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "SupersededByGameId",
                table: "Games",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Games_SupersededByGameId",
                table: "Games",
                column: "SupersededByGameId");

            migrationBuilder.AddForeignKey(
                name: "FK_Games_Games_SupersededByGameId",
                table: "Games",
                column: "SupersededByGameId",
                principalTable: "Games",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Games_Games_SupersededByGameId",
                table: "Games");

            migrationBuilder.DropIndex(
                name: "IX_Games_SupersededByGameId",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "IsLeagueConfirmed",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "SupersededByGameId",
                table: "Games");
        }
    }
}
