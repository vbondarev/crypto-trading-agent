using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simulator.Application.Storage.Migrations;

/// <inheritdoc />
public partial class _20261222134545_NewsArchive : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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
        migrationBuilder.Sql("""
            CREATE TABLE coverage_scans (
                source text NOT NULL, completed bigint NOT NULL, started bigint NOT NULL,
                pages integer NOT NULL, publications integer NOT NULL,
                CONSTRAINT "PK_coverage_scans" PRIMARY KEY (source, completed)
            );
            CREATE TABLE publication_observations (
                publication_id text NOT NULL,
                observed bigint NOT NULL,
                CONSTRAINT "PK_publication_observations" PRIMARY KEY (publication_id, observed),
                CONSTRAINT "FK_publication_observations_publication_versions_publication_id"
                    FOREIGN KEY (publication_id) REFERENCES publication_versions(id) ON DELETE CASCADE
            );
            CREATE TABLE project_sources (
                symbol text NOT NULL, asset text NOT NULL, url text NOT NULL, host text NOT NULL,
                format text NOT NULL, proof text NOT NULL, status text NOT NULL, last_success bigint,
                CONSTRAINT "PK_project_sources" PRIMARY KEY (symbol, url)
            );
            INSERT INTO project_sources (symbol,asset,url,host,format,proof,status)
            SELECT symbol,asset,url,host,format,proof,'verified' FROM (VALUES
              ('ETHUSDT','ethereum:eth','https://ethereum.org/what-is-ether/','ethereum.org','html','https://ethereum.org/what-is-ether/'),
              ('ETHUSDT','ethereum:eth','https://ethereum.org/developers/docs/','ethereum.org','html','https://ethereum.org/what-is-ether/'),
              ('ETHUSDT','ethereum:eth','https://blog.ethereum.org/en/feed.xml','blog.ethereum.org','rss','https://ethereum.org/what-is-ether/'),
              ('ATOMUSDT','cosmoshub:uatom','https://cosmos.network/explore','cosmos.network','html','https://docs.cosmos.network/hub/latest'),
              ('ATOMUSDT','cosmoshub:uatom','https://docs.cosmos.network/hub/latest','docs.cosmos.network','html','https://docs.cosmos.network/hub/latest'),
              ('ATOMUSDT','cosmoshub:uatom','https://cosmos.network/blog/cosmoverse-2025-the-future-of-cosmos-the-cosmos-stack-hub-and-atom',
                'cosmos.network','html','https://docs.cosmos.network/hub/latest')
            ) AS seed(symbol,asset,url,host,format,proof);
            GRANT SELECT, UPDATE(last_success) ON project_sources TO research_app;
            """);
        migrationBuilder.Sql("GRANT SELECT, INSERT ON coverage_scans, publication_versions, publication_observations, event_versions, research_news TO research_app");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "coverage_scans");
        migrationBuilder.DropTable(name: "publication_observations");
        migrationBuilder.DropTable(name: "project_sources");
        migrationBuilder.DropTable(
            name: "event_versions");

        migrationBuilder.DropTable(
            name: "publication_versions");

        migrationBuilder.DropTable(
            name: "research_news");
    }
}
