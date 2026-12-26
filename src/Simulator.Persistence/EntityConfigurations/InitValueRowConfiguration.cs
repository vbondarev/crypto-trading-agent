using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class InitValueRowConfiguration : IEntityTypeConfiguration<InitValueRow>
{
    public void Configure(EntityTypeBuilder<InitValueRow> builder)
    {
        builder.ToTable("init_values", t => t.ExcludeFromMigrations());
        builder.HasKey(x => new { x.TableName, x.RowKey }).HasName("init_values_pkey");
        builder.Property(x => x.Payload).HasColumnType("jsonb");
    }
}
