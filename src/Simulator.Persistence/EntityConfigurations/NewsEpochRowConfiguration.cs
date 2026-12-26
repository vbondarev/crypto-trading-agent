using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsEpochRowConfiguration : IEntityTypeConfiguration<NewsEpochRow>
{
    public void Configure(EntityTypeBuilder<NewsEpochRow> builder)
    {
        builder.ToTable("news_epochs", t => t.ExcludeFromMigrations());
        builder.HasKey(x => x.Revision).HasName("news_epochs_pkey");
        builder.Property(x => x.Revision).ValueGeneratedNever();
        builder.Property(x => x.Generation).ValueGeneratedOnAddOrUpdate();
    }
}
