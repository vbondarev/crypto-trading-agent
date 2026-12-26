using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsRowConfiguration : IEntityTypeConfiguration<NewsRow>
{
    public void Configure(EntityTypeBuilder<NewsRow> builder)
    {
        builder.ToTable("research_news");
        builder.HasKey(x => x.RunId);
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
    }
}
