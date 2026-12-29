using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class StrategyVersionEntityConfiguration : IEntityTypeConfiguration<StrategyVersionEntity>
{
    public void Configure(EntityTypeBuilder<StrategyVersionEntity> b)
    {
        b.ToTable("strategy_versions");
        b.HasKey(x => new { x.AccountId, x.Id });
        b.HasOne<AccountRow>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<StrategyVersionEntity>().WithMany().HasForeignKey(x => new { x.AccountId, x.ParentId }).OnDelete(DeleteBehavior.NoAction);
        b.HasIndex(x => new { x.AccountId, x.ParentId });
        b.HasIndex(x => new { x.AccountId, x.Fingerprint }).IsUnique();
    }
}
