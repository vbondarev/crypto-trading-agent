using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class ParametersRowConfiguration : IEntityTypeConfiguration<ParametersRow>
{
    public void Configure(EntityTypeBuilder<ParametersRow> builder)
    {
        builder.ToTable("research_parameters");
        builder.HasKey(x => x.RunId);
        builder.ToTable(t => t.HasCheckConstraint("valid_parameters",
            "side IN ('LONG','SHORT') AND end_at > start_at AND deposit > 0 AND capital >= deposit AND leverage BETWEEN 1 AND 5 AND reinvest BETWEEN 0 AND 100 AND gain >= 0 AND loss >= 0 AND sensitivity BETWEEN 0 AND 100"));
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
    }
}
