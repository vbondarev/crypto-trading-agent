using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class CandleLeaseConfiguration : IEntityTypeConfiguration<CandleLease>
{
    public void Configure(EntityTypeBuilder<CandleLease> builder)
    {
        builder.ToTable("candle_leases");
        builder.HasIndex(x => x.InstrumentId);
        builder.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
        builder.HasIndex(x => x.ExpiresAt);
    }
}
