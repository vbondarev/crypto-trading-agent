using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class RunRowConfiguration : IEntityTypeConfiguration<RunRow>
{
    public void Configure(EntityTypeBuilder<RunRow> builder)
    {
        builder.ToTable("research_runs");
        builder.HasIndex(x => x.InstrumentId);
        builder.HasOne<AccountRow>().WithMany().HasForeignKey(x => x.AccountId);
        builder.Property(x => x.RunNo).ValueGeneratedOnAdd();
        builder.HasIndex(x => x.RunNo).IsUnique();
        builder.HasIndex(x => new { x.AccountId, x.RequestKey }).IsUnique();
        builder.HasIndex(x => x.AccountId).IsUnique().HasFilter("active");
        builder.Property(x => x.Preparation).HasColumnType("jsonb");
        builder.Property(x => x.MarketCursor).HasColumnType("jsonb");
        builder.Property(x => x.Results).HasColumnType("jsonb");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("run_state", "active = (status IN ('Preparing','Starting','Analysis','Recovery')) AND active = (finished_at IS NULL) AND (active OR NOT cancelling) AND generation > 0 AND sequence_no >= 0");
            t.HasCheckConstraint("run_status", "status IN ('Preparing','MissingData','Starting','Analysis','Recovery','Completed','Error','Cancelled','Checked','MarketReady')");
        });
        builder.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
    }
}
