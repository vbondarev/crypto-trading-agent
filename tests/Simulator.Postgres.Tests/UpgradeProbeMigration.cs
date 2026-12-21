using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Simulator.Postgres.Tests;

[DbContext(typeof(UpgradeProbe))]
[Migration(Id)]
public sealed class UpgradeProbeMigration : Migration
{
    internal const string Id = "20990101000000_TestUpgrade";

    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<int>("upgrade_marker", "accounts", nullable: false, defaultValue: 7);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("upgrade_marker", "accounts");
}
