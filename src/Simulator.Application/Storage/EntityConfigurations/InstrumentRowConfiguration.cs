using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class InstrumentRowConfiguration : IEntityTypeConfiguration<InstrumentRow>
{
    public void Configure(EntityTypeBuilder<InstrumentRow> builder)
    {
        builder.ToTable("instruments");
        builder.ToTable(t => t.HasCheckConstraint("instruments_positive_id", "id>0"));
        builder.HasIndex(x => new { x.Exchange, x.Market, x.Symbol }).IsUnique();
    }
}
