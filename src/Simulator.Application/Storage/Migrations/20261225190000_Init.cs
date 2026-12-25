using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Simulator.Application.Storage.Migrations;

/// <inheritdoc />
public partial class _20261225190000_Init : Migration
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
            name: "coverage_scans",
            columns: table => new
            {
                source = table.Column<string>(type: "text", nullable: false),
                completed = table.Column<long>(type: "bigint", nullable: false),
                started = table.Column<long>(type: "bigint", nullable: false),
                pages = table.Column<int>(type: "integer", nullable: false),
                publications = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_coverage_scans", x => new { x.source, x.completed });
            });

        migrationBuilder.CreateTable(
            name: "event_versions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                body = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_event_versions", x => x.id);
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
            name: "project_sources",
            columns: table => new
            {
                symbol = table.Column<string>(type: "text", nullable: false),
                url = table.Column<string>(type: "text", nullable: false),
                asset = table.Column<string>(type: "text", nullable: false),
                host = table.Column<string>(type: "text", nullable: false),
                format = table.Column<string>(type: "text", nullable: false),
                proof = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                last_success = table.Column<long>(type: "bigint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_sources", x => new { x.symbol, x.url });
            });

        migrationBuilder.CreateTable(
            name: "publication_versions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                body = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_publication_versions", x => x.id);
            });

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

        migrationBuilder.CreateTable(
            name: "candle_versions",
            columns: table => new
            {
                revision_id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                minutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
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
                table.CheckConstraint("valid_candle", "minutes IN (1,60) AND opened_at % (minutes * 60000) = 0 AND closed_at = opened_at + minutes * 60000 AND available_at >= closed_at AND low > 0 AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0");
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
            name: "publication_observations",
            columns: table => new
            {
                publication_id = table.Column<string>(type: "text", nullable: false),
                observed = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_publication_observations", x => new { x.publication_id, x.observed });
                table.ForeignKey(
                    name: "FK_publication_observations_publication_versions_publication_id",
                    column: x => x.publication_id,
                    principalTable: "publication_versions",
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
            name: "research_news",
            columns: table => new
            {
                run_id = table.Column<Guid>(type: "uuid", nullable: false),
                sources = table.Column<string>(type: "text", nullable: false),
                evidence = table.Column<string>(type: "text", nullable: false),
                report = table.Column<string>(type: "text", nullable: false),
                digest = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_research_news", x => x.run_id);
                table.ForeignKey(
                    name: "FK_research_news_research_runs_run_id",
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

        migrationBuilder.CreateIndex(
            name: "IX_accounts_codex_owner_key",
            table: "accounts",
            column: "codex_owner_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_candle_leases_expires_at",
            table: "candle_leases",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "IX_candle_leases_instrument_id",
            table: "candle_leases",
            column: "instrument_id");

        migrationBuilder.CreateIndex(
            name: "ix_candle_series",
            table: "candle_versions",
            columns: new[] { "instrument_id", "minutes", "opened_at", "revision_id" });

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
            GRANT SELECT, INSERT, DELETE ON candle_leases TO research_app;
            GRANT SELECT, UPDATE(last_success) ON project_sources TO research_app;
            GRANT SELECT, INSERT ON coverage_scans, publication_versions, publication_observations,
                event_versions, research_news TO research_app;

            ALTER TABLE instruments ADD CONSTRAINT instruments_positive_id CHECK (id>0);
            CREATE FUNCTION public.valid_coin_networks(entries jsonb) RETURNS boolean
              LANGUAGE sql IMMUTABLE STRICT SET search_path = pg_catalog, pg_temp AS $body$
                SELECT jsonb_typeof(entries)='object' AND NOT EXISTS (
                    SELECT FROM jsonb_each(entries) e
                    WHERE e.key !~ '^[a-z][a-z0-9-]*$'
                       OR jsonb_typeof(e.value) NOT IN ('string','null')
                       OR (e.value #>> '{}') ~ '(^$|[[:space:][:cntrl:]])')
              $body$;

            CREATE TABLE coins (
                id bigint GENERATED BY DEFAULT AS IDENTITY (START WITH 101) PRIMARY KEY CHECK (id>0),
                symbol text NOT NULL CHECK (btrim(symbol) <> ''),
                name text NOT NULL CHECK (btrim(name) <> ''),
                network jsonb NOT NULL DEFAULT '{}' CONSTRAINT networks_valid CHECK (public.valid_coin_networks(network)),
                instrument_id bigint REFERENCES instruments DEFERRABLE INITIALLY DEFERRED
            );
            CREATE UNIQUE INDEX coins_instrument ON coins(instrument_id) WHERE instrument_id IS NOT NULL;
            GRANT SELECT ON coins TO research_app;
            CREATE TABLE init_values (
                table_name text NOT NULL,
                row_key text NOT NULL,
                payload jsonb NOT NULL,
                PRIMARY KEY (table_name,row_key)
            );
            CREATE TABLE init_state (
                id integer PRIMARY KEY CHECK (id = 1),
                ready boolean NOT NULL
            );
            GRANT SELECT ON init_state TO research_app;

            CREATE EXTENSION IF NOT EXISTS btree_gist;
            ALTER TABLE history_ranges ADD CONSTRAINT disjoint_ranges EXCLUDE USING gist
                (run_id WITH =, instrument_id WITH =, int8range(start_at, end_at, '[)') WITH &&);
            GRANT SELECT, INSERT ON accounts, research_parameters, research_changes, instruments,
                candle_versions, history_ranges, history_pages, market_inputs TO research_app;
            GRANT SELECT, INSERT, UPDATE ON research_runs TO research_app;
            GRANT SELECT, INSERT, UPDATE (accepted_at, snapshot) ON market_results TO research_app;
            GRANT USAGE ON SEQUENCE accounts_id_seq, instruments_id_seq,
                research_runs_run_no_seq, candle_versions_revision_id_seq TO research_app;
            CREATE TABLE news_publishers (
                id text PRIMARY KEY CHECK (id ~ '^[a-z0-9-]{1,60}$'),
                name text NOT NULL CHECK (btrim(name) <> ''),
                category text NOT NULL CHECK (category IN ('macro','crypto','project')),
                purpose text CHECK (purpose IN ('primary','discovery','context')),
                competence text NOT NULL DEFAULT '',
                reserve boolean NOT NULL DEFAULT false,
                selected boolean NOT NULL DEFAULT false,
                CHECK (reserve OR purpose IS NOT NULL)
            );
            CREATE TABLE news_channels (
                id text PRIMARY KEY CHECK (id ~ '^[a-zA-Z0-9-]{1,96}$'),
                publisher text NOT NULL REFERENCES news_publishers,
                format text NOT NULL CHECK (format IN ('rss','atom','html','bybit','okx','bls1','bls2','fred','register','unknown')),
                url text NOT NULL,
                topic text NOT NULL,
                enabled boolean NOT NULL DEFAULT false,
                parameters jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(parameters) = 'object'),
                revision uuid NOT NULL DEFAULT gen_random_uuid(),
                verification text NOT NULL DEFAULT 'pending' CHECK (verification IN ('pending','origin','trial','verified','failed')),
                checked_at timestamptz,
                automatic boolean NOT NULL DEFAULT false,
                proof text,
                limitations text NOT NULL DEFAULT 'Охват истории не установлен',
                CHECK (verification = 'pending' OR (checked_at IS NOT NULL AND length(btrim(proof)) > 0 AND proof IS NOT NULL)),
                CHECK (NOT automatic OR verification = 'verified'),
                UNIQUE(publisher,url,topic)
            );
            -- Копируем поля без внешних ключей и уникальности URL: история живёт дольше канала.
            CREATE TABLE news_channel_history (
                LIKE news_channels,
                archived_at timestamptz NOT NULL,
                PRIMARY KEY (revision)
            );
            CREATE INDEX news_channel_history_by_id ON news_channel_history(id, archived_at);
            CREATE FUNCTION archive_news_channel() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                INSERT INTO public.news_channel_history SELECT OLD.*, clock_timestamp();
                IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                RETURN NEW;
            END $body$;
            CREATE TRIGGER archive_news_channel BEFORE UPDATE OR DELETE ON news_channels
                FOR EACH ROW EXECUTE FUNCTION archive_news_channel();

            ALTER TABLE project_sources ADD COLUMN channel_id text REFERENCES news_channels;
            CREATE TABLE news_directory (
                singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
                storage_id uuid NOT NULL DEFAULT gen_random_uuid(),
                generation bigint NOT NULL DEFAULT 1
            );
            CREATE FUNCTION news_directory_changed() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, public, pg_temp AS $body$
            BEGIN
                PERFORM pg_advisory_xact_lock(231,1);
                UPDATE news_directory SET generation=generation+1;
                RETURN NULL;
            END $body$;
            CREATE TRIGGER coin_binding_changed AFTER INSERT OR DELETE OR UPDATE OF id,instrument_id ON coins
                FOR EACH ROW EXECUTE FUNCTION news_directory_changed();
            CREATE TRIGGER news_publisher_edit AFTER INSERT OR UPDATE OR DELETE ON news_publishers
                FOR EACH STATEMENT EXECUTE FUNCTION news_directory_changed();
            CREATE TRIGGER news_channel_edit AFTER INSERT OR UPDATE OR DELETE ON news_channels
                FOR EACH STATEMENT EXECUTE FUNCTION news_directory_changed();
            CREATE TRIGGER news_project_edit AFTER INSERT OR DELETE OR UPDATE OF symbol,asset,url,host,format,proof,status,channel_id ON project_sources
                FOR EACH STATEMENT EXECUTE FUNCTION news_directory_changed();

            CREATE FUNCTION news_channel_revision() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                IF NEW.id <> OLD.id THEN RAISE EXCEPTION 'Stable channel id required'; END IF;
                IF (NEW.publisher,NEW.format,NEW.url,NEW.topic,NEW.parameters) IS DISTINCT FROM
                   (OLD.publisher,OLD.format,OLD.url,OLD.topic,OLD.parameters) THEN
                    NEW.verification='pending';
                    NEW.checked_at=NULL;
                    NEW.automatic=false;
                    NEW.proof=NULL;
                    NEW.limitations='Требуется повторная проверка';
                END IF;
                NEW.revision=gen_random_uuid();
                RETURN NEW;
            END $body$;
            CREATE TRIGGER news_channel_revision BEFORE UPDATE ON news_channels
                FOR EACH ROW EXECUTE FUNCTION news_channel_revision();

            CREATE FUNCTION news_publisher_revision() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                UPDATE news_channels SET verification='pending',checked_at=NULL,proof=NULL,automatic=false
                    WHERE publisher=NEW.id;
                RETURN NEW;
            END $body$;
            CREATE TRIGGER news_publisher_revision AFTER UPDATE OF name,category,purpose,competence ON news_publishers
                FOR EACH ROW EXECUTE FUNCTION news_publisher_revision();
            GRANT SELECT ON news_directory,news_publishers,news_channels TO research_app;

            CREATE UNIQUE INDEX news_channel_identity ON news_channels(revision);
            CREATE TABLE news_requests (
                run_id uuid PRIMARY KEY REFERENCES research_runs(id) ON DELETE CASCADE,
                snapshot text NOT NULL
            );
            GRANT SELECT, INSERT ON news_requests TO research_app;
            CREATE TABLE news_epochs (
                revision uuid PRIMARY KEY,
                generation bigint NOT NULL
            );
            CREATE TABLE news_evidence (
                revision uuid NOT NULL, publication_id text NOT NULL REFERENCES publication_versions,
                observed bigint NOT NULL, available bigint NOT NULL, phase_at bigint NOT NULL,
                PRIMARY KEY(revision,publication_id,observed,phase_at)
            );
            CREATE INDEX news_evidence_phase ON news_evidence(revision,phase_at,available);
            CREATE INDEX news_evidence_available ON news_evidence(revision,available);
            CREATE TABLE news_facts (
                revision uuid NOT NULL, id text NOT NULL, publication_id text NOT NULL REFERENCES publication_versions,
                phase_at bigint NOT NULL, available bigint NOT NULL, author text NOT NULL, action text NOT NULL,
                scope text NOT NULL, phase text NOT NULL, supersedes text, withdrawn boolean NOT NULL DEFAULT false,
                PRIMARY KEY(revision,id,available)
            );
            CREATE INDEX news_facts_phase ON news_facts(revision,phase_at,available);
            CREATE INDEX news_facts_evidence ON news_facts(publication_id);
            CREATE TABLE news_intervals (
                revision uuid NOT NULL, from_ms bigint NOT NULL, to_ms bigint NOT NULL,
                observed bigint NOT NULL, expires bigint NOT NULL, complete boolean NOT NULL, reason text NOT NULL,
                pages integer NOT NULL CHECK (pages >= 0), items integer NOT NULL CHECK (items >= 0),
                CHECK (from_ms < to_ms), PRIMARY KEY(revision,from_ms,to_ms,observed)
            );
            CREATE INDEX news_intervals_end ON news_intervals(revision,to_ms,expires);
            CREATE FUNCTION news_recorded() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public AS $body$
            BEGIN
                PERFORM pg_advisory_xact_lock(232,hashtext(NEW.revision::text));
                INSERT INTO public.news_epochs(revision,generation) VALUES(NEW.revision,1)
                ON CONFLICT(revision) DO UPDATE SET generation=news_epochs.generation+1;
                RETURN NEW;
            END $body$;
            REVOKE ALL ON FUNCTION news_recorded() FROM PUBLIC;
            CREATE TRIGGER evidence_added AFTER INSERT ON news_evidence FOR EACH ROW EXECUTE FUNCTION news_recorded();
            CREATE TRIGGER fact_added AFTER INSERT ON news_facts FOR EACH ROW EXECUTE FUNCTION news_recorded();
            CREATE TRIGGER interval_added AFTER INSERT ON news_intervals FOR EACH ROW EXECUTE FUNCTION news_recorded();
            GRANT SELECT ON news_epochs TO research_app;
            GRANT SELECT, INSERT ON news_evidence,news_facts,news_intervals TO research_app;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Восстановите согласованную резервную копию с архивом.");
}
