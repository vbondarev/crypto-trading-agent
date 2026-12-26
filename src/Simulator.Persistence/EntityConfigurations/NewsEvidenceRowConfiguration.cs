using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class NewsEvidenceRowConfiguration : IEntityTypeConfiguration<NewsEvidenceRow>
{
    public void Configure(EntityTypeBuilder<NewsEvidenceRow> builder)
    {
        builder.ToTable("news_evidence", t => t.ExcludeFromMigrations());
        builder.HasKey(x => new { x.Revision, x.PublicationId, x.Observed, x.PhaseAt }).HasName("news_evidence_pkey");
        builder.HasOne<PublicationRow>().WithMany().HasForeignKey(x => x.PublicationId)
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("news_evidence_publication_id_fkey");
        builder.HasIndex(x => new { x.Revision, x.Available }).HasDatabaseName("news_evidence_available");
        builder.HasIndex(x => new { x.Revision, x.PhaseAt, x.Available }).HasDatabaseName("news_evidence_phase");
    }
}
