using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class PublicationObservationRowConfiguration : IEntityTypeConfiguration<PublicationObservationRow>
{
    public void Configure(EntityTypeBuilder<PublicationObservationRow> builder)
    {
        builder.ToTable("publication_observations");
        builder.HasKey(x => new { x.PublicationId, x.Observed });
        builder.HasOne<PublicationRow>().WithMany().HasForeignKey(x => x.PublicationId);
    }
}
