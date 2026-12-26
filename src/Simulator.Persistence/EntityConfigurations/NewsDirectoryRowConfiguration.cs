using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsDirectoryRowConfiguration : IEntityTypeConfiguration<NewsDirectoryRow>
{
    public void Configure(EntityTypeBuilder<NewsDirectoryRow> builder)
    {
        builder.ToTable("news_directory", t =>
        {
            t.ExcludeFromMigrations();
            t.HasCheckConstraint("news_directory_singleton_check", "singleton");
        });
        builder.HasKey(x => x.Singleton).HasName("news_directory_pkey");
        builder.Property(x => x.Singleton).HasDefaultValueSql("true");
        builder.Property(x => x.StorageId).HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.Generation).HasDefaultValueSql("1").ValueGeneratedOnAddOrUpdate();
    }
}
