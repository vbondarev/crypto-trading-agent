using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class RangeRowConfiguration : IEntityTypeConfiguration<RangeRow>
{
    public void Configure(EntityTypeBuilder<RangeRow> builder)
    {
        builder.ToTable("history_ranges");
        builder.HasKey(x => new { x.RunId, x.InstrumentId, x.StartAt });
        builder.ToTable(t => t.HasCheckConstraint("valid_range", "end_at > start_at AND revision_limit >= 0"));
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
        builder.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
    }
}
