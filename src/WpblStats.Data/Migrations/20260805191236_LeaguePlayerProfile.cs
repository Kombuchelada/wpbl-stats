using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WpblStats.Data.Migrations
{
    /// <inheritdoc />
    public partial class LeaguePlayerProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Bio",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateOnly>(
                name: "Birthdate",
                table: "Players",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HometownCity",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "HometownCountry",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "HometownState",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Instagram",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LeagueJersey",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LeagueName",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LeagueProfileUrl",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PortraitUrl",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PrimaryPosition",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TikTok",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Twitter",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "YouTube",
                table: "Players",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Bio",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "Birthdate",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "HometownCity",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "HometownCountry",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "HometownState",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "Instagram",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "LeagueJersey",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "LeagueName",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "LeagueProfileUrl",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "PortraitUrl",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "PrimaryPosition",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "TikTok",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "Twitter",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "YouTube",
                table: "Players");
        }
    }
}
