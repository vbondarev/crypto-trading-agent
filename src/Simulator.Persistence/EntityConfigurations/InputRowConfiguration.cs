using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class InputRowConfiguration : IEntityTypeConfiguration<InputRow>
{
    public void Configure(EntityTypeBuilder<InputRow> builder)
    {
        builder.ToTable("market_inputs", t =>
            t.HasCheckConstraint("market_inputs_metadata", "input_bytes = octet_length(input_body) AND octet_length(input_digest) = 32 AND input_digest = sha256(convert_to(input_body, 'UTF8'))"));
        builder.HasKey(x => new { x.RunId, x.InstrumentId, x.EdgeAt });
        builder.HasIndex(x => x.InstrumentId);
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
        builder.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
    }
}
