using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsPublisherRowConfiguration : IEntityTypeConfiguration<NewsPublisherRow>
{
    public void Configure(EntityTypeBuilder<NewsPublisherRow> builder)
    {
        builder.ToTable("news_publishers", t =>
        {
            t.ExcludeFromMigrations();
            t.HasCheckConstraint("news_publishers_category_check", "category IN ('macro', 'crypto', 'project')");
            t.HasCheckConstraint("news_publishers_check", "reserve OR (purpose IS NOT NULL)");
            t.HasCheckConstraint("news_publishers_id_check", "id ~ '^[a-z0-9-]{1,60}$'");
            t.HasCheckConstraint("news_publishers_name_check", "btrim(name) <> ''");
            t.HasCheckConstraint("news_publishers_purpose_check", "purpose IN ('primary', 'discovery', 'context')");
        });
        builder.HasKey(x => x.Id).HasName("news_publishers_pkey");
        builder.Property(x => x.Competence).HasDefaultValueSql("''::text");
        builder.Property(x => x.Reserve).HasDefaultValueSql("false");
        builder.Property(x => x.Selected).HasDefaultValueSql("false");
    }
}
