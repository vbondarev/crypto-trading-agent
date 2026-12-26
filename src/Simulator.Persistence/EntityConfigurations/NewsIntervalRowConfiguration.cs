using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsIntervalRowConfiguration : IEntityTypeConfiguration<NewsIntervalRow>
{
    public void Configure(EntityTypeBuilder<NewsIntervalRow> builder)
    {
        builder.ToTable("news_intervals", t =>
        {
            t.ExcludeFromMigrations();
            t.HasCheckConstraint("news_intervals_metadata", "reason_bytes = octet_length(reason)");
            t.HasCheckConstraint("news_intervals_check", "from_ms < to_ms");
            t.HasCheckConstraint("news_intervals_items_check", "items >= 0");
            t.HasCheckConstraint("news_intervals_pages_check", "pages >= 0");
        });
        builder.HasKey(x => new { x.Revision, x.FromMs, x.ToMs, x.Observed }).HasName("news_intervals_pkey");
        builder.HasIndex(x => new { x.Revision, x.ToMs, x.Expires }).HasDatabaseName("news_intervals_end");
    }
}
