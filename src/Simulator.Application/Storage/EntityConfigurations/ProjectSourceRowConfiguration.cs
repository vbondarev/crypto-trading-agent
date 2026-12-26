using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class ProjectSourceRowConfiguration : IEntityTypeConfiguration<ProjectSourceRow>
{
    public void Configure(EntityTypeBuilder<ProjectSourceRow> builder)
    {
        builder.ToTable("project_sources");
        builder.HasKey(x => new { x.Symbol, x.Url });
    }
}
