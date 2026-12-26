using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsFactRowConfiguration : IEntityTypeConfiguration<NewsFactRow>
{
    public void Configure(EntityTypeBuilder<NewsFactRow> builder)
    {
        builder.ToTable("news_facts", t =>
        {
            t.ExcludeFromMigrations();
            t.HasCheckConstraint("news_facts_metadata", "fact_bytes = octet_length(ROW(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn)::text)");
        });
        builder.HasKey(x => new { x.Revision, x.Id, x.Available }).HasName("news_facts_pkey");
        builder.Property(x => x.Withdrawn).HasDefaultValueSql("false");
        builder.HasOne<PublicationRow>().WithMany().HasForeignKey(x => x.PublicationId)
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("news_facts_publication_id_fkey");
        builder.HasIndex(x => x.PublicationId).HasDatabaseName("news_facts_evidence");
        builder.HasIndex(x => new { x.Revision, x.PhaseAt, x.Available }).HasDatabaseName("news_facts_phase");
    }
}
