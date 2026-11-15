using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlayerCanonicalProviderId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CanonicalProviderId",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Every player her own page, which is what the site has shown until now and so
            // a reading of the data rather than a placeholder for it — but not what the rule
            // says for an aliased woman. The ledger goes to 10 in the same commit, so the
            // replay that follows the deploy recomputes the season lines and applies the
            // rule before anything is served under it for long (issue #227). The scaffolded
            // empty string would be a link to /players/ in the meantime.
            migrationBuilder.Sql("""UPDATE "Players" SET "CanonicalProviderId" = "ProviderId";""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CanonicalProviderId",
                table: "Players");
        }
    }
}
