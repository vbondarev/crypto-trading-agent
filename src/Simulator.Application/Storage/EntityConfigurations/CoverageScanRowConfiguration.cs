using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class CoverageScanRowConfiguration : IEntityTypeConfiguration<CoverageScanRow>
{
    public void Configure(EntityTypeBuilder<CoverageScanRow> builder)
    {
        builder.ToTable("coverage_scans");
        builder.HasKey(x => new { x.Source, x.Completed });
    }
}
