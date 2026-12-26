using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class ResultRowConfiguration : IEntityTypeConfiguration<ResultRow>
{
    public void Configure(EntityTypeBuilder<ResultRow> builder)
    {
        builder.ToTable("market_results");
        builder.HasKey(x => x.RunId);
        builder.ToTable(t => t.HasCheckConstraint("snapshot_time", "(snapshot IS NULL) = (accepted_at IS NULL)"));
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
    }
}
