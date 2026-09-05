using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class GamePhaseAndRound : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing rows get a phase that can be read back, not the scaffolded empty
            // string, which is no member of the enum and would throw on the first query
            // that touched a game. It is a placeholder and not a classification: the
            // ledger goes to 8 in the same commit, so the archive replays and each of
            // these is overwritten by what the classifier makes of the snapshot the row
            // came from (issue #212).
            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "Games",
                type: "text",
                nullable: false,
                defaultValue: "RegularSeason");

            migrationBuilder.AddColumn<string>(
                name: "Round",
                table: "Games",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Phase",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "Round",
                table: "Games");
        }
    }
}
