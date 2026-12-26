using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class CandleLeaseConfiguration : IEntityTypeConfiguration<CandleLease>
{
    public void Configure(EntityTypeBuilder<CandleLease> builder)
    {
        builder.ToTable("candle_leases");
        builder.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
        builder.HasIndex(x => x.ExpiresAt);
    }
}
