using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class InitStateRowConfiguration : IEntityTypeConfiguration<InitStateRow>
{
    public void Configure(EntityTypeBuilder<InitStateRow> builder)
    {
        builder.ToTable("init_state", t =>
        {
            t.ExcludeFromMigrations();
            t.HasCheckConstraint("init_state_id_check", "id = 1");
        });
        builder.HasKey(x => x.Id).HasName("init_state_pkey");
        builder.Property(x => x.Id).ValueGeneratedNever();
    }
}
