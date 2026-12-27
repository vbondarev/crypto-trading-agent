using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class TechnicalRowConfiguration : IEntityTypeConfiguration<TechnicalRow>
{
    public void Configure(EntityTypeBuilder<TechnicalRow> builder)
    {
        builder.ToTable("technical_results");
        builder.HasKey(x => x.RunId);
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
    }
}
