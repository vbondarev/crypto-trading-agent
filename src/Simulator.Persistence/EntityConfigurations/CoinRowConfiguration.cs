using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.EntityConfigurations;

internal sealed class CoinRowConfiguration : IEntityTypeConfiguration<CoinRow>
{
    public void Configure(EntityTypeBuilder<CoinRow> builder)
    {
        builder.ToTable("coins", t =>
        {
            t.ExcludeFromMigrations();
            t.HasCheckConstraint("coins_id_check", "id > 0");
            t.HasCheckConstraint("coins_name_check", "btrim(name) <> ''");
            t.HasCheckConstraint("coins_symbol_check", "btrim(symbol) <> ''");
            t.HasCheckConstraint("networks_valid", "valid_coin_networks(network)");
        });
        builder.HasKey(x => x.Id).HasName("coins_pkey");
        // Отложенная проверка внешнего ключа остаётся в DDL Init.
        builder.Property(x => x.Id).UseIdentityByDefaultColumn().HasIdentityOptions(startValue: 101);
        builder.Property(x => x.Network).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId)
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("coins_instrument_id_fkey");
        builder.HasIndex(x => x.InstrumentId).IsUnique().HasFilter("instrument_id IS NOT NULL").HasDatabaseName("coins_instrument");
    }
}
