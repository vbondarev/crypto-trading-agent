using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsChannelRowConfiguration : IEntityTypeConfiguration<NewsChannelRow>
{
    public void Configure(EntityTypeBuilder<NewsChannelRow> builder)
    {
        builder.ToTable("news_channels", t =>
        {
            t.ExcludeFromMigrations();
            t.HasCheckConstraint("news_channels_check", "(verification = 'pending') OR ((checked_at IS NOT NULL) AND (length(btrim(proof)) > 0) AND (proof IS NOT NULL))");
            t.HasCheckConstraint("news_channels_check1", "(NOT automatic) OR (verification = 'verified')");
            t.HasCheckConstraint("news_channels_format_check", "format IN ('rss', 'atom', 'html', 'bybit', 'okx', 'bls1', 'bls2', 'fred', 'register', 'unknown')");
            t.HasCheckConstraint("news_channels_id_check", "id ~ '^[a-zA-Z0-9-]{1,96}$'");
            t.HasCheckConstraint("news_channels_parameters_check", "jsonb_typeof(parameters) = 'object'");
            t.HasCheckConstraint("news_channels_verification_check", "verification IN ('pending', 'origin', 'trial', 'verified', 'failed')");
        });
        builder.HasKey(x => x.Id).HasName("news_channels_pkey");
        builder.Property(x => x.Enabled).HasDefaultValueSql("false");
        builder.Property(x => x.Parameters).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.Property(x => x.Revision).HasDefaultValueSql("gen_random_uuid()").ValueGeneratedOnAddOrUpdate();
        builder.Property(x => x.Verification).HasDefaultValueSql("'pending'::text");
        builder.Property(x => x.Automatic).HasDefaultValueSql("false");
        builder.Property(x => x.Limitations).HasDefaultValueSql("'Охват истории не установлен'::text");
        builder.HasOne<NewsPublisherRow>().WithMany().HasForeignKey(x => x.Publisher)
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("news_channels_publisher_fkey");
        builder.HasAlternateKey(x => new { x.Publisher, x.Url, x.Topic }).HasName("news_channels_publisher_url_topic_key");
        builder.HasIndex(x => x.Revision).IsUnique().HasDatabaseName("news_channel_identity");
    }
}
