using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Многомерный массив задан генератором EF

namespace Simulator.Application.Storage.Migrations;

/// <inheritdoc />
public partial class _20261221152930_Init : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "accounts",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                codex_owner_key = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_accounts", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "instruments",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                exchange = table.Column<string>(type: "text", nullable: false),
                market = table.Column<string>(type: "text", nullable: false),
                symbol = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_instruments", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "candle_versions",
            columns: table => new
            {
                revision_id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                instrument_id = table.Column<long>(type: "bigint", nullable: false),
                opened_at = table.Column<long>(type: "bigint", nullable: false),
                closed_at = table.Column<long>(type: "bigint", nullable: false),
                available_at = table.Column<long>(type: "bigint", nullable: false),
                open = table.Column<decimal>(type: "numeric", nullable: false),
                high = table.Column<decimal>(type: "numeric", nullable: false),
                low = table.Column<decimal>(type: "numeric", nullable: false),
                close = table.Column<decimal>(type: "numeric", nullable: false),
                volume = table.Column<decimal>(type: "numeric", nullable: true),
                source = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_candle_versions", x => x.revision_id);
                table.CheckConstraint("valid_candle", "opened_at % 60000 = 0 AND closed_at = opened_at + 60000 AND available_at >= closed_at AND low > 0 AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0");
                table.ForeignKey(
                    name: "FK_candle_versions_instruments_instrument_id",
                    column: x => x.instrument_id,
                    principalTable: "instruments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "research_runs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                run_no = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                account_id = table.Column<long>(type: "bigint", nullable: false),
                instrument_id = table.Column<long>(type: "bigint", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                base_revision = table.Column<long>(type: "bigint", nullable: true),
                request_key = table.Column<string>(type: "text", nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                instruction_version = table.Column<string>(type: "text", nullable: false),
                methodology_version = table.Column<string>(type: "text", nullable: false),
                api_version = table.Column<string>(type: "text", nullable: false),
                results = table.Column<string>(type: "jsonb", nullable: false),
                original_trace_id = table.Column<string>(type: "text", nullable: true),
                data_version = table.Column<string>(type: "text", nullable: true),
                preparation = table.Column<string>(type: "jsonb", nullable: true),
                coordinator_session_id = table.Column<string>(type: "text", nullable: true),
                current_action = table.Column<string>(type: "text", nullable: true),
                reason = table.Column<string>(type: "text", nullable: true),
                warning = table.Column<string>(type: "text", nullable: true),
                market_cursor = table.Column<string>(type: "jsonb", nullable: true),
                market_digest = table.Column<string>(type: "text", nullable: true),
                active = table.Column<bool>(type: "boolean", nullable: false),
                is_probe = table.Column<bool>(type: "boolean", nullable: false),
                cancelling = table.Column<bool>(type: "boolean", nullable: false),
                context_read = table.Column<bool>(type: "boolean", nullable: false),
                generation = table.Column<int>(type: "integer", nullable: false),
                sequence_no = table.Column<int>(type: "integer", nullable: false),
                stage = table.Column<int>(type: "integer", nullable: false),
                done = table.Column<int>(type: "integer", nullable: true),
                total = table.Column<int>(type: "integer", nullable: true),
                retry_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                finished_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_research_runs", x => x.id);
                table.CheckConstraint("run_state", "active = (status IN ('Preparing','Starting','Analysis','Recovery')) AND active = (finished_at IS NULL) AND (active OR NOT cancelling) AND generation > 0 AND sequence_no >= 0");
                table.CheckConstraint("run_status", "status IN ('Preparing','MissingData','Starting','Analysis','Recovery','Completed','Error','Cancelled','Checked','MarketReady')");
                table.ForeignKey(
                    name: "FK_research_runs_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_research_runs_instruments_instrument_id",
                    column: x => x.instrument_id,
                    principalTable: "instruments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "history_pages",
            columns: table => new
            {
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                filter_key = table.Column<string>(type: "text", nullable: false),
                cursor_key = table.Column<string>(type: "text", nullable: false),
                response_body = table.Column<string>(type: "text", nullable: false),
                next_cursor = table.Column<string>(type: "text", nullable: true),
                issued_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_history_pages", x => new { x.run_id, x.filter_key, x.cursor_key });
                table.ForeignKey(
                    name: "FK_history_pages_research_runs_run_id",
                    column: x => x.run_id,
                    principalTable: "research_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "history_ranges",
            columns: table => new
            {
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                instrument_id = table.Column<long>(type: "bigint", nullable: false),
                start_at = table.Column<long>(type: "bigint", nullable: false),
                end_at = table.Column<long>(type: "bigint", nullable: false),
                revision_limit = table.Column<long>(type: "bigint", nullable: false),
                digest = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_history_ranges", x => new { x.run_id, x.instrument_id, x.start_at });
                table.CheckConstraint("valid_range", "end_at > start_at AND revision_limit >= 0");
                table.ForeignKey(
                    name: "FK_history_ranges_instruments_instrument_id",
                    column: x => x.instrument_id,
                    principalTable: "instruments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_history_ranges_research_runs_run_id",
                    column: x => x.run_id,
                    principalTable: "research_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "market_inputs",
            columns: table => new
            {
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                instrument_id = table.Column<long>(type: "bigint", nullable: false),
                edge_at = table.Column<long>(type: "bigint", nullable: false),
                input_body = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_market_inputs", x => new { x.run_id, x.instrument_id, x.edge_at });
                table.ForeignKey(
                    name: "FK_market_inputs_instruments_instrument_id",
                    column: x => x.instrument_id,
                    principalTable: "instruments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_market_inputs_research_runs_run_id",
                    column: x => x.run_id,
                    principalTable: "research_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "market_results",
            columns: table => new
            {
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                calculation_digest = table.Column<string>(type: "text", nullable: false),
                calculation = table.Column<string>(type: "text", nullable: false),
                calculated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                snapshot = table.Column<string>(type: "text", nullable: true),
                accepted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_market_results", x => x.run_id);
                table.CheckConstraint("snapshot_time", "(snapshot IS NULL) = (accepted_at IS NULL)");
                table.ForeignKey(
                    name: "FK_market_results_research_runs_run_id",
                    column: x => x.run_id,
                    principalTable: "research_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "research_changes",
            columns: table => new
            {
                version = table.Column<long>(type: "bigint", nullable: false),
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                recorded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                state = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_research_changes", x => x.version);
                table.ForeignKey(
                    name: "FK_research_changes_research_runs_run_id",
                    column: x => x.run_id,
                    principalTable: "research_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "research_parameters",
            columns: table => new
            {
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                side = table.Column<string>(type: "text", nullable: false),
                start_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                end_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                deposit = table.Column<decimal>(type: "numeric", nullable: false),
                capital = table.Column<decimal>(type: "numeric", nullable: false),
                gain = table.Column<decimal>(type: "numeric", nullable: false),
                loss = table.Column<decimal>(type: "numeric", nullable: false),
                sensitivity = table.Column<decimal>(type: "numeric", nullable: false),
                leverage = table.Column<int>(type: "integer", nullable: false),
                reinvest = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_research_parameters", x => x.run_id);
                table.CheckConstraint("valid_parameters", "side IN ('LONG','SHORT') AND end_at > start_at AND deposit > 0 AND capital >= deposit AND leverage BETWEEN 1 AND 5 AND reinvest BETWEEN 0 AND 100 AND gain >= 0 AND loss >= 0 AND sensitivity BETWEEN 0 AND 100");
                table.ForeignKey(
                    name: "FK_research_parameters_research_runs_run_id",
                    column: x => x.run_id,
                    principalTable: "research_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "instruments",
            columns: new[] { "id", "exchange", "market", "symbol" },
            values: new object[,]
            {
                { -2L, "Bybit", "linear", "ETHUSDT" },
                { -1L, "Bybit", "linear", "BTCUSDT" }
            });

        migrationBuilder.CreateIndex(
            name: "IX_accounts_codex_owner_key",
            table: "accounts",
            column: "codex_owner_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_candle_versions_instrument_id_opened_at_revision_id",
            table: "candle_versions",
            columns: new[] { "instrument_id", "opened_at", "revision_id" });

        migrationBuilder.CreateIndex(
            name: "IX_history_ranges_instrument_id",
            table: "history_ranges",
            column: "instrument_id");

        migrationBuilder.CreateIndex(
            name: "IX_instruments_exchange_market_symbol",
            table: "instruments",
            columns: new[] { "exchange", "market", "symbol" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_market_inputs_instrument_id",
            table: "market_inputs",
            column: "instrument_id");

        migrationBuilder.CreateIndex(
            name: "IX_research_changes_run_id",
            table: "research_changes",
            column: "run_id");

        migrationBuilder.CreateIndex(
            name: "IX_research_runs_account_id",
            table: "research_runs",
            column: "account_id",
            unique: true,
            filter: "active");

        migrationBuilder.CreateIndex(
            name: "IX_research_runs_account_id_request_key",
            table: "research_runs",
            columns: new[] { "account_id", "request_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_research_runs_instrument_id",
            table: "research_runs",
            column: "instrument_id");

        migrationBuilder.CreateIndex(
            name: "IX_research_runs_run_no",
            table: "research_runs",
            column: "run_no",
            unique: true);

        migrationBuilder.Sql("""
            CREATE EXTENSION IF NOT EXISTS btree_gist;
            ALTER TABLE history_ranges ADD CONSTRAINT disjoint_ranges EXCLUDE USING gist
                (run_id WITH =, instrument_id WITH =, int8range(start_at, end_at, '[)') WITH &&);
            GRANT SELECT, INSERT ON accounts, research_parameters, research_changes, instruments,
                candle_versions, history_ranges, history_pages, market_inputs TO research_app;
            GRANT SELECT, INSERT, UPDATE ON research_runs TO research_app;
            GRANT SELECT, INSERT, UPDATE (accepted_at, snapshot) ON market_results TO research_app;
            GRANT USAGE ON SEQUENCE accounts_id_seq, instruments_id_seq,
                research_runs_run_no_seq, candle_versions_revision_id_seq TO research_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "candle_versions");

        migrationBuilder.DropTable(
            name: "history_pages");

        migrationBuilder.DropTable(
            name: "history_ranges");

        migrationBuilder.DropTable(
            name: "market_inputs");

        migrationBuilder.DropTable(
            name: "market_results");

        migrationBuilder.DropTable(
            name: "research_changes");

        migrationBuilder.DropTable(
            name: "research_parameters");

        migrationBuilder.DropTable(
            name: "research_runs");

        migrationBuilder.DropTable(
            name: "accounts");

        migrationBuilder.DropTable(
            name: "instruments");
    }
}
