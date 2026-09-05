using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class SeasonLinePhase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SeasonPitchingLines_SeasonId_PlayerId",
                table: "SeasonPitchingLines");

            migrationBuilder.DropIndex(
                name: "IX_SeasonFieldingLines_SeasonId_PlayerId",
                table: "SeasonFieldingLines");

            migrationBuilder.DropIndex(
                name: "IX_SeasonBattingLines_SeasonId_PlayerId",
                table: "SeasonBattingLines");

            // Every existing row is a regular-season total, and here that is a reading
            // rather than a placeholder: the ledger went to 8 one commit ago, so the
            // archive has already replayed and every game the site holds has been through
            // the classifier — all fifty-nine of them regular season, the postseason not
            // having started. So the value below is what a recompute would write, which is
            // why nothing forces one (issue #213). The scaffolded empty string is not a
            // member of the enum and would throw on the first read either way.
            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "SeasonPitchingLines",
                type: "text",
                nullable: false,
                defaultValue: "RegularSeason");

            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "SeasonFieldingLines",
                type: "text",
                nullable: false,
                defaultValue: "RegularSeason");

            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "SeasonBattingLines",
                type: "text",
                nullable: false,
                defaultValue: "RegularSeason");

            migrationBuilder.CreateIndex(
                name: "IX_SeasonPitchingLines_SeasonId_Phase_PlayerId",
                table: "SeasonPitchingLines",
                columns: new[] { "SeasonId", "Phase", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeasonFieldingLines_SeasonId_Phase_PlayerId",
                table: "SeasonFieldingLines",
                columns: new[] { "SeasonId", "Phase", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeasonBattingLines_SeasonId_Phase_PlayerId",
                table: "SeasonBattingLines",
                columns: new[] { "SeasonId", "Phase", "PlayerId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SeasonPitchingLines_SeasonId_Phase_PlayerId",
                table: "SeasonPitchingLines");

            migrationBuilder.DropIndex(
                name: "IX_SeasonFieldingLines_SeasonId_Phase_PlayerId",
                table: "SeasonFieldingLines");

            migrationBuilder.DropIndex(
                name: "IX_SeasonBattingLines_SeasonId_Phase_PlayerId",
                table: "SeasonBattingLines");

            migrationBuilder.DropColumn(
                name: "Phase",
                table: "SeasonPitchingLines");

            migrationBuilder.DropColumn(
                name: "Phase",
                table: "SeasonFieldingLines");

            migrationBuilder.DropColumn(
                name: "Phase",
                table: "SeasonBattingLines");

            migrationBuilder.CreateIndex(
                name: "IX_SeasonPitchingLines_SeasonId_PlayerId",
                table: "SeasonPitchingLines",
                columns: new[] { "SeasonId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeasonFieldingLines_SeasonId_PlayerId",
                table: "SeasonFieldingLines",
                columns: new[] { "SeasonId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeasonBattingLines_SeasonId_PlayerId",
                table: "SeasonBattingLines",
                columns: new[] { "SeasonId", "PlayerId" },
                unique: true);
        }
    }
}
