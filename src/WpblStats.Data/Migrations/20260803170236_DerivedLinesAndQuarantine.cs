using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class DerivedLinesAndQuarantine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Explicit default so the column can be added to a database that already
            // holds games (the scaffolded AddColumn had none and failed on live data).
            migrationBuilder.AddColumn<List<string>>(
                name: "QuarantineReasons",
                table: "Games",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.CreateTable(
                name: "DerivedBattingLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GameId = table.Column<int>(type: "integer", nullable: false),
                    TeamId = table.Column<int>(type: "integer", nullable: false),
                    PlayerId = table.Column<int>(type: "integer", nullable: false),
                    PlateAppearances = table.Column<int>(type: "integer", nullable: false),
                    AtBats = table.Column<int>(type: "integer", nullable: false),
                    Runs = table.Column<int>(type: "integer", nullable: false),
                    Hits = table.Column<int>(type: "integer", nullable: false),
                    Doubles = table.Column<int>(type: "integer", nullable: false),
                    Triples = table.Column<int>(type: "integer", nullable: false),
                    HomeRuns = table.Column<int>(type: "integer", nullable: false),
                    RunsBattedIn = table.Column<int>(type: "integer", nullable: false),
                    Walks = table.Column<int>(type: "integer", nullable: false),
                    HitByPitch = table.Column<int>(type: "integer", nullable: false),
                    Strikeouts = table.Column<int>(type: "integer", nullable: false),
                    StolenBases = table.Column<int>(type: "integer", nullable: false),
                    CaughtStealing = table.Column<int>(type: "integer", nullable: false),
                    SacrificeFlies = table.Column<int>(type: "integer", nullable: false),
                    SacrificeHits = table.Column<int>(type: "integer", nullable: false),
                    HitIntoDoublePlays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DerivedBattingLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DerivedBattingLines_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DerivedBattingLines_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DerivedBattingLines_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DerivedPitchingLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GameId = table.Column<int>(type: "integer", nullable: false),
                    TeamId = table.Column<int>(type: "integer", nullable: false),
                    PlayerId = table.Column<int>(type: "integer", nullable: false),
                    Outs = table.Column<int>(type: "integer", nullable: false),
                    BattersFaced = table.Column<int>(type: "integer", nullable: false),
                    Hits = table.Column<int>(type: "integer", nullable: false),
                    Runs = table.Column<int>(type: "integer", nullable: false),
                    EarnedRuns = table.Column<int>(type: "integer", nullable: false),
                    Walks = table.Column<int>(type: "integer", nullable: false),
                    HitByPitch = table.Column<int>(type: "integer", nullable: false),
                    Strikeouts = table.Column<int>(type: "integer", nullable: false),
                    HomeRuns = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DerivedPitchingLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DerivedPitchingLines_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DerivedPitchingLines_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DerivedPitchingLines_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DerivedBattingLines_GameId_PlayerId",
                table: "DerivedBattingLines",
                columns: new[] { "GameId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DerivedBattingLines_PlayerId",
                table: "DerivedBattingLines",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_DerivedBattingLines_TeamId",
                table: "DerivedBattingLines",
                column: "TeamId");

            migrationBuilder.CreateIndex(
                name: "IX_DerivedPitchingLines_GameId_PlayerId",
                table: "DerivedPitchingLines",
                columns: new[] { "GameId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DerivedPitchingLines_PlayerId",
                table: "DerivedPitchingLines",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_DerivedPitchingLines_TeamId",
                table: "DerivedPitchingLines",
                column: "TeamId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DerivedBattingLines");

            migrationBuilder.DropTable(
                name: "DerivedPitchingLines");

            migrationBuilder.DropColumn(
                name: "QuarantineReasons",
                table: "Games");
        }
    }
}
