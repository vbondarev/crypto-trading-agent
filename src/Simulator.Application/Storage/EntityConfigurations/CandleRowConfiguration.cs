using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class CandleRowConfiguration : IEntityTypeConfiguration<CandleRow>
{
    public void Configure(EntityTypeBuilder<CandleRow> builder)
    {
        builder.ToTable("candle_versions");
        builder.HasKey(x => x.RevisionId);
        builder.Property(x => x.Minutes).HasDefaultValue(1);
        builder.HasIndex(x => new { x.InstrumentId, x.Minutes, x.OpenedAt, x.RevisionId }).HasDatabaseName("ix_candle_series");
        builder.ToTable(t => t.HasCheckConstraint("valid_candle",
            "minutes IN (1,60) AND opened_at % (minutes * 60000) = 0 AND closed_at = opened_at + minutes * 60000 AND available_at >= closed_at AND low > 0 AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0"));
        builder.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
    }
}
