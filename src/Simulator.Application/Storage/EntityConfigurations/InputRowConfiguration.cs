using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class InputRowConfiguration : IEntityTypeConfiguration<InputRow>
{
    public void Configure(EntityTypeBuilder<InputRow> builder)
    {
        builder.ToTable("market_inputs");
        builder.HasKey(x => new { x.RunId, x.InstrumentId, x.EdgeAt });
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
        builder.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
    }
}
