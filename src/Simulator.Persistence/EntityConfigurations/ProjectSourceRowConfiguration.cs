using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class ProjectSourceRowConfiguration : IEntityTypeConfiguration<ProjectSourceRow>
{
    public void Configure(EntityTypeBuilder<ProjectSourceRow> builder)
    {
        builder.ToTable("project_sources");
        builder.HasKey(x => new { x.Symbol, x.Url });
        builder.HasOne<NewsChannelRow>()
            .WithMany().HasForeignKey(x => x.ChannelId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("project_sources_channel_id_fkey");
    }
}
