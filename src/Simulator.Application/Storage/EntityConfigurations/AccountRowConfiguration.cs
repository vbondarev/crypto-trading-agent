using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class AccountRowConfiguration : IEntityTypeConfiguration<AccountRow>
{
    public void Configure(EntityTypeBuilder<AccountRow> builder)
    {
        builder.ToTable("accounts");
        builder.HasIndex(x => x.CodexOwnerKey).IsUnique();
    }
}
