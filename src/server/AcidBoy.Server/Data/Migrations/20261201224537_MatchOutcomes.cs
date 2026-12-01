using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcidBoy.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class MatchOutcomes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DecidedAt",
                table: "Matches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Draws",
                table: "Matches",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "EndedById",
                table: "Matches",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GameKey",
                table: "Matches",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "GuestWins",
                table: "Matches",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HostWins",
                table: "Matches",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "WinnerId",
                table: "Matches",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PlayerGameRecords",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    GameKey = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Wins = table.Column<int>(type: "integer", nullable: false),
                    Losses = table.Column<int>(type: "integer", nullable: false),
                    Draws = table.Column<int>(type: "integer", nullable: false),
                    RoundsWon = table.Column<int>(type: "integer", nullable: false),
                    RoundsLost = table.Column<int>(type: "integer", nullable: false),
                    LastPlayedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerGameRecords", x => new { x.AccountId, x.GameKey });
                    table.ForeignKey(
                        name: "FK_PlayerGameRecords_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Matches_GameKey_DecidedAt",
                table: "Matches",
                columns: new[] { "GameKey", "DecidedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PlayerGameRecords_GameKey_Wins",
                table: "PlayerGameRecords",
                columns: new[] { "GameKey", "Wins" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlayerGameRecords");

            migrationBuilder.DropIndex(
                name: "IX_Matches_GameKey_DecidedAt",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "DecidedAt",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "Draws",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "EndedById",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "GameKey",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "GuestWins",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "HostWins",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "WinnerId",
                table: "Matches");
        }
    }
}
