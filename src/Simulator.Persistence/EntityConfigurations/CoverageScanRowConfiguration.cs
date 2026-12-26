using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class CoverageScanRowConfiguration : IEntityTypeConfiguration<CoverageScanRow>
{
    public void Configure(EntityTypeBuilder<CoverageScanRow> builder)
    {
        builder.ToTable("coverage_scans");
        builder.HasKey(x => new { x.Source, x.Completed });
    }
}
