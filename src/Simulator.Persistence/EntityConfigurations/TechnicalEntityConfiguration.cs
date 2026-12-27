using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class TechnicalEntityConfiguration : IEntityTypeConfiguration<TechnicalEntity>
{
    public void Configure(EntityTypeBuilder<TechnicalEntity> builder)
    {
        builder.ToTable("technical_results");
        builder.HasKey(x => x.RunId);
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
    }
}
