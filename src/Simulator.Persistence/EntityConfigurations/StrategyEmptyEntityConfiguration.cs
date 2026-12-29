using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class StrategyEmptyEntityConfiguration : IEntityTypeConfiguration<StrategyEmptyEntity>
{
    public void Configure(EntityTypeBuilder<StrategyEmptyEntity> b)
    {
        b.ToTable("strategy_empty");
        b.HasKey(x => x.RunId);
        b.HasOne<RunRow>().WithMany().HasForeignKey(x => new { x.AccountId, x.RunId })
            .HasPrincipalKey(x => new { x.AccountId, x.Id }).OnDelete(DeleteBehavior.NoAction);
        b.HasIndex(x => new { x.AccountId, x.RunId });
    }
}
