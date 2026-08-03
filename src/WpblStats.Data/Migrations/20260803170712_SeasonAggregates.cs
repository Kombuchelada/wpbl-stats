using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class SeasonAggregates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SeasonBattingLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SeasonId = table.Column<int>(type: "integer", nullable: false),
                    TeamId = table.Column<int>(type: "integer", nullable: false),
                    PlayerId = table.Column<int>(type: "integer", nullable: false),
                    Games = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("PK_SeasonBattingLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SeasonBattingLines_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SeasonBattingLines_Seasons_SeasonId",
                        column: x => x.SeasonId,
                        principalTable: "Seasons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SeasonBattingLines_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SeasonPitchingLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SeasonId = table.Column<int>(type: "integer", nullable: false),
                    TeamId = table.Column<int>(type: "integer", nullable: false),
                    PlayerId = table.Column<int>(type: "integer", nullable: false),
                    Games = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("PK_SeasonPitchingLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SeasonPitchingLines_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SeasonPitchingLines_Seasons_SeasonId",
                        column: x => x.SeasonId,
                        principalTable: "Seasons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SeasonPitchingLines_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SeasonBattingLines_PlayerId",
                table: "SeasonBattingLines",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_SeasonBattingLines_SeasonId_PlayerId",
                table: "SeasonBattingLines",
                columns: new[] { "SeasonId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeasonBattingLines_TeamId",
                table: "SeasonBattingLines",
                column: "TeamId");

            migrationBuilder.CreateIndex(
                name: "IX_SeasonPitchingLines_PlayerId",
                table: "SeasonPitchingLines",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_SeasonPitchingLines_SeasonId_PlayerId",
                table: "SeasonPitchingLines",
                columns: new[] { "SeasonId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeasonPitchingLines_TeamId",
                table: "SeasonPitchingLines",
                column: "TeamId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SeasonBattingLines");

            migrationBuilder.DropTable(
                name: "SeasonPitchingLines");
        }
    }
}
