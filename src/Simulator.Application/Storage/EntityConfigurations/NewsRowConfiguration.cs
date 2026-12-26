using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class NewsRowConfiguration : IEntityTypeConfiguration<NewsRow>
{
    public void Configure(EntityTypeBuilder<NewsRow> builder)
    {
        builder.ToTable("research_news");
        builder.HasKey(x => x.RunId);
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
    }
}
