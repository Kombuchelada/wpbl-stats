using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class TeamCanonicalProviderId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CanonicalProviderId",
                table: "Teams",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Every team its own club, which is what the site has shown until now — right
            // for every row but the four postseason ones, which the alias table gives to
            // their clubs. The ledger goes to 11 in the same commit, so the replay that
            // follows the deploy re-runs the games-index upsert that applies the table
            // (issue #236). The scaffolded empty string would be a link to /teams/ in the
            // meantime.
            migrationBuilder.Sql("""UPDATE "Teams" SET "CanonicalProviderId" = "ProviderId";""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CanonicalProviderId",
                table: "Teams");
        }
    }
}
