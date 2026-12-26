using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsChannelHistoryRowConfiguration : IEntityTypeConfiguration<NewsChannelHistoryRow>
{
    public void Configure(EntityTypeBuilder<NewsChannelHistoryRow> builder)
    {
        builder.ToTable("news_channel_history", t => t.ExcludeFromMigrations());
        builder.HasKey(x => x.Revision).HasName("news_channel_history_pkey");
        builder.Property(x => x.Id).IsRequired();
        builder.Property(x => x.Parameters).HasColumnType("jsonb");
        builder.Property(x => x.Revision).ValueGeneratedNever();
        builder.HasIndex(x => new { x.Id, x.ArchivedAt }).HasDatabaseName("news_channel_history_by_id");
    }
}
