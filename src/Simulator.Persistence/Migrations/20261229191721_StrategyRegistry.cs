using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simulator.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261229191721_StrategyRegistry : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_research_runs_account_id_id",
            table: "research_runs",
            columns: new[] { "account_id", "id" });

        migrationBuilder.CreateTable(
            name: "strategy_empty",
            columns: table => new
            {
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<long>(type: "bigint", nullable: false),
                finished_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_strategy_empty", x => x.run_id);
                table.ForeignKey(
                    name: "FK_strategy_empty_research_runs_account_id_run_id",
                    columns: x => new { x.account_id, x.run_id },
                    principalTable: "research_runs",
                    principalColumns: new[] { "account_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "strategy_versions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<long>(type: "bigint", nullable: false),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                revision = table.Column<int>(type: "integer", nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                definition = table.Column<string>(type: "text", nullable: false),
                built = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_strategy_versions", x => new { x.account_id, x.id });
                table.ForeignKey(
                    name: "FK_strategy_versions_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "FK_strategy_versions_strategy_versions_account_id_parent_id",
                    columns: x => new { x.account_id, x.parent_id },
                    principalTable: "strategy_versions",
                    principalColumns: new[] { "account_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "strategy_attempts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<long>(type: "bigint", nullable: false),
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                version_id = table.Column<Guid>(type: "uuid", nullable: false),
                agent = table.Column<string>(type: "text", nullable: false),
                hypothesis = table.Column<string>(type: "text", nullable: false),
                conditions_key = table.Column<string>(type: "text", nullable: false),
                terms = table.Column<string>(type: "text", nullable: false),
                started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                finished_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                outcome = table.Column<string>(type: "text", nullable: true),
                completed = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_strategy_attempts", x => x.id);
                table.CheckConstraint("strategy_outcome", "(finished_at IS NULL) = (outcome IS NULL) AND (NOT completed OR outcome IS NOT NULL)");
                table.ForeignKey(
                    name: "FK_strategy_attempts_research_runs_account_id_run_id",
                    columns: x => new { x.account_id, x.run_id },
                    principalTable: "research_runs",
                    principalColumns: new[] { "account_id", "id" });
                table.ForeignKey(
                    name: "FK_strategy_attempts_strategy_versions_account_id_version_id",
                    columns: x => new { x.account_id, x.version_id },
                    principalTable: "strategy_versions",
                    principalColumns: new[] { "account_id", "id" });
            });

        migrationBuilder.CreateIndex(
            name: "active_strategy",
            table: "strategy_attempts",
            columns: new[] { "account_id", "version_id" },
            unique: true,
            filter: "finished_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_strategy_attempts_account_id_run_id",
            table: "strategy_attempts",
            columns: new[] { "account_id", "run_id" });

        migrationBuilder.CreateIndex(
            name: "IX_strategy_attempts_account_id_version_id",
            table: "strategy_attempts",
            columns: new[] { "account_id", "version_id" });

        migrationBuilder.CreateIndex(
            name: "IX_strategy_attempts_account_id_version_id_conditions_key",
            table: "strategy_attempts",
            columns: new[] { "account_id", "version_id", "conditions_key" },
            unique: true,
            filter: "completed");

        migrationBuilder.CreateIndex(
            name: "IX_strategy_empty_account_id_run_id",
            table: "strategy_empty",
            columns: new[] { "account_id", "run_id" });

        migrationBuilder.CreateIndex(
            name: "IX_strategy_versions_account_id_fingerprint",
            table: "strategy_versions",
            columns: new[] { "account_id", "fingerprint" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_strategy_versions_account_id_parent_id",
            table: "strategy_versions",
            columns: new[] { "account_id", "parent_id" });

        // Права роли приложения задаёт мигратор, без изменения определений и владельцев.
        migrationBuilder.Sql("""
            GRANT SELECT, INSERT ON strategy_versions, strategy_attempts, strategy_empty TO research_app;
            GRANT UPDATE (built) ON strategy_versions TO research_app;
            GRANT UPDATE (expires_at, finished_at, outcome, completed) ON strategy_attempts TO research_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "strategy_attempts");

        migrationBuilder.DropTable(
            name: "strategy_empty");

        migrationBuilder.DropTable(
            name: "strategy_versions");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_research_runs_account_id_id",
            table: "research_runs");
    }
}
