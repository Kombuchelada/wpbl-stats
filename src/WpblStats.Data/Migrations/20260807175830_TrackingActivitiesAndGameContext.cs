using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class TrackingActivitiesAndGameContext : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsNoContest",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPostSeason",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsSuspended",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsWeatherDelay",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "Games",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TimeZone",
                table: "Games",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Venue",
                table: "Games",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "VenueAddress",
                table: "Games",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "VenueCity",
                table: "Games",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "VenueState",
                table: "Games",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "VenueZip",
                table: "Games",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "TrackingActivities",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GameId = table.Column<int>(type: "integer", nullable: false),
                    ActivityId = table.Column<string>(type: "text", nullable: false),
                    TrackingSource = table.Column<string>(type: "text", nullable: false),
                    SessionId = table.Column<string>(type: "text", nullable: false),
                    PlayId = table.Column<string>(type: "text", nullable: false),
                    EventType = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Inning = table.Column<int>(type: "integer", nullable: true),
                    Half = table.Column<string>(type: "text", nullable: true),
                    PitcherProviderId = table.Column<string>(type: "text", nullable: false),
                    BatterProviderId = table.Column<string>(type: "text", nullable: false),
                    TrackingPitcherId = table.Column<string>(type: "text", nullable: false),
                    TrackingBatterId = table.Column<string>(type: "text", nullable: false),
                    PitcherName = table.Column<string>(type: "text", nullable: false),
                    BatterName = table.Column<string>(type: "text", nullable: false),
                    PitchType = table.Column<string>(type: "text", nullable: false),
                    HitType = table.Column<string>(type: "text", nullable: false),
                    ReleaseSpeed = table.Column<double>(type: "double precision", nullable: true),
                    SpinRateRpm = table.Column<double>(type: "double precision", nullable: true),
                    Extension = table.Column<double>(type: "double precision", nullable: true),
                    VerticalBreak = table.Column<double>(type: "double precision", nullable: true),
                    HorizontalBreak = table.Column<double>(type: "double precision", nullable: true),
                    PlateLocationHeight = table.Column<double>(type: "double precision", nullable: true),
                    PlateLocationSide = table.Column<double>(type: "double precision", nullable: true),
                    ExitSpeed = table.Column<double>(type: "double precision", nullable: true),
                    LaunchAngleDeg = table.Column<double>(type: "double precision", nullable: true),
                    HorizontalAngleDeg = table.Column<double>(type: "double precision", nullable: true),
                    Distance = table.Column<double>(type: "double precision", nullable: true),
                    SpeedUnit = table.Column<string>(type: "text", nullable: false),
                    DistanceUnit = table.Column<string>(type: "text", nullable: false),
                    SnapshotKey = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrackingActivities", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TrackingActivities_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TrackingActivities_GameId_ActivityId",
                table: "TrackingActivities",
                columns: new[] { "GameId", "ActivityId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TrackingActivities");

            migrationBuilder.DropColumn(
                name: "IsNoContest",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "IsPostSeason",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "IsSuspended",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "IsWeatherDelay",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "TimeZone",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "Venue",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "VenueAddress",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "VenueCity",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "VenueState",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "VenueZip",
                table: "Games");
        }
    }
}
