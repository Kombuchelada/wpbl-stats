using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class BoxscoreLineStats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BattersFaced",
                table: "PitchingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HitByPitch",
                table: "PitchingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HomeRuns",
                table: "PitchingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CaughtStealing",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Doubles",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HitByPitch",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HitIntoDoublePlays",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HomeRuns",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "SacrificeFlies",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "SacrificeHits",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "StolenBases",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Triples",
                table: "BattingLines",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BattersFaced",
                table: "PitchingLines");

            migrationBuilder.DropColumn(
                name: "HitByPitch",
                table: "PitchingLines");

            migrationBuilder.DropColumn(
                name: "HomeRuns",
                table: "PitchingLines");

            migrationBuilder.DropColumn(
                name: "CaughtStealing",
                table: "BattingLines");

            migrationBuilder.DropColumn(
                name: "Doubles",
                table: "BattingLines");

            migrationBuilder.DropColumn(
                name: "HitByPitch",
                table: "BattingLines");

            migrationBuilder.DropColumn(
                name: "HitIntoDoublePlays",
                table: "BattingLines");

            migrationBuilder.DropColumn(
                name: "HomeRuns",
                table: "BattingLines");

            migrationBuilder.DropColumn(
                name: "SacrificeFlies",
                table: "BattingLines");

            migrationBuilder.DropColumn(
                name: "SacrificeHits",
                table: "BattingLines");

            migrationBuilder.DropColumn(
                name: "StolenBases",
                table: "BattingLines");

            migrationBuilder.DropColumn(
                name: "Triples",
                table: "BattingLines");
        }
    }
}
