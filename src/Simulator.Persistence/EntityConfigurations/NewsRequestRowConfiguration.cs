using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsRequestRowConfiguration : IEntityTypeConfiguration<NewsRequestRow>
{
    public void Configure(EntityTypeBuilder<NewsRequestRow> builder)
    {
        builder.ToTable("news_requests", t => t.ExcludeFromMigrations());
        builder.HasKey(x => x.RunId).HasName("news_requests_pkey");
        builder.Property(x => x.RunId).ValueGeneratedNever();
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("news_requests_run_id_fkey");
    }
}
