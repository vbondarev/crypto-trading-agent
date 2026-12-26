using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Entities;

namespace Simulator.Postgres.Tests;

// Контекст только для проверки обновления на одноразовой базе с применённой Init.
internal sealed class UpgradeProbe(string connection) : DbContext
{
    public DbSet<AccountRow> Accounts { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql(connection);

    protected override void OnModelCreating(ModelBuilder model)
    {
        var accounts = model.Entity<AccountRow>();
        accounts.ToTable("accounts");
        accounts.Property(x => x.Id).HasColumnName("id");
        accounts.Property(x => x.CodexOwnerKey).HasColumnName("codex_owner_key");
        accounts.Property(x => x.CreatedAt).HasColumnName("created_at");
        accounts.Property<int>("UpgradeMarker").HasColumnName("upgrade_marker");
    }
}
