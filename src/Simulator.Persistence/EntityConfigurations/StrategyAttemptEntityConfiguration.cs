using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class StrategyAttemptEntityConfiguration : IEntityTypeConfiguration<StrategyAttemptEntity>
{
    public void Configure(EntityTypeBuilder<StrategyAttemptEntity> b)
    {
        b.ToTable("strategy_attempts");
        b.HasKey(x => x.Id);
        b.HasOne<RunRow>().WithMany().HasForeignKey(x => new { x.AccountId, x.RunId })
            .HasPrincipalKey(x => new { x.AccountId, x.Id }).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<StrategyVersionEntity>().WithMany().HasForeignKey(x => new { x.AccountId, x.VersionId }).OnDelete(DeleteBehavior.NoAction);
        b.HasIndex(x => new { x.AccountId, x.RunId });
        b.HasIndex(x => new { x.AccountId, x.VersionId });
        b.HasIndex(x => new { x.AccountId, x.VersionId }, "active_strategy").IsUnique().HasFilter("finished_at IS NULL");
        b.HasIndex(x => new { x.AccountId, x.VersionId, x.ConditionsKey }).IsUnique().HasFilter("completed");
        b.ToTable(t => t.HasCheckConstraint("strategy_outcome",
            "(finished_at IS NULL) = (outcome IS NULL) AND (NOT completed OR outcome IS NOT NULL)"));
    }
}
