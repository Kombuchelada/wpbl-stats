using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class PublishedLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PublishedBattingLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GameId = table.Column<int>(type: "integer", nullable: false),
                    TeamId = table.Column<int>(type: "integer", nullable: false),
                    PlayerId = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false),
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
                    table.PrimaryKey("PK_PublishedBattingLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PublishedBattingLines_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PublishedBattingLines_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PublishedBattingLines_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PublishedPitchingLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GameId = table.Column<int>(type: "integer", nullable: false),
                    TeamId = table.Column<int>(type: "integer", nullable: false),
                    PlayerId = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false),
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
                    table.PrimaryKey("PK_PublishedPitchingLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PublishedPitchingLines_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PublishedPitchingLines_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PublishedPitchingLines_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PublishedBattingLines_GameId_PlayerId",
                table: "PublishedBattingLines",
                columns: new[] { "GameId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PublishedBattingLines_PlayerId",
                table: "PublishedBattingLines",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_PublishedBattingLines_TeamId",
                table: "PublishedBattingLines",
                column: "TeamId");

            migrationBuilder.CreateIndex(
                name: "IX_PublishedPitchingLines_GameId_PlayerId",
                table: "PublishedPitchingLines",
                columns: new[] { "GameId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PublishedPitchingLines_PlayerId",
                table: "PublishedPitchingLines",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_PublishedPitchingLines_TeamId",
                table: "PublishedPitchingLines",
                column: "TeamId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PublishedBattingLines");

            migrationBuilder.DropTable(
                name: "PublishedPitchingLines");
        }
    }
}
