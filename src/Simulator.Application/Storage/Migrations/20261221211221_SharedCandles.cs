using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simulator.Application.Storage.Migrations;

/// <inheritdoc />
public partial class _20261221211221_SharedCandles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_candle_versions_instrument_id_opened_at_revision_id",
            table: "candle_versions");

        migrationBuilder.DropCheckConstraint(
            name: "valid_candle",
            table: "candle_versions");

        migrationBuilder.AddColumn<int>(
            name: "minutes",
            table: "candle_versions",
            type: "integer",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.CreateTable(
            name: "candle_leases",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                instrument_id = table.Column<long>(type: "bigint", nullable: false),
                minutes = table.Column<int>(type: "integer", nullable: false),
                start_at = table.Column<long>(type: "bigint", nullable: false),
                end_at = table.Column<long>(type: "bigint", nullable: false),
                expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_candle_leases", x => x.id);
                table.ForeignKey(
                    name: "FK_candle_leases_instruments_instrument_id",
                    column: x => x.instrument_id,
                    principalTable: "instruments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_candle_series",
            table: "candle_versions",
            columns: new[] { "instrument_id", "minutes", "opened_at", "revision_id" });

        migrationBuilder.AddCheckConstraint(
            name: "valid_candle",
            table: "candle_versions",
            sql: "minutes IN (1,60) AND opened_at % (minutes * 60000) = 0 AND closed_at = opened_at + minutes * 60000 AND available_at >= closed_at AND low > 0 AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0");

        migrationBuilder.CreateIndex(
            name: "IX_candle_leases_expires_at",
            table: "candle_leases",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "IX_candle_leases_instrument_id",
            table: "candle_leases",
            column: "instrument_id");

        migrationBuilder.Sql("GRANT SELECT, INSERT, DELETE ON candle_leases TO research_app");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "candle_leases");

        migrationBuilder.DropIndex(
            name: "ix_candle_series",
            table: "candle_versions");

        migrationBuilder.DropCheckConstraint(
            name: "valid_candle",
            table: "candle_versions");

        migrationBuilder.DropColumn(
            name: "minutes",
            table: "candle_versions");

        migrationBuilder.CreateIndex(
            name: "IX_candle_versions_instrument_id_opened_at_revision_id",
            table: "candle_versions",
            columns: new[] { "instrument_id", "opened_at", "revision_id" });

        migrationBuilder.AddCheckConstraint(
            name: "valid_candle",
            table: "candle_versions",
            sql: "opened_at % 60000 = 0 AND closed_at = opened_at + 60000 AND available_at >= closed_at AND low > 0 AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0");
    }
}
