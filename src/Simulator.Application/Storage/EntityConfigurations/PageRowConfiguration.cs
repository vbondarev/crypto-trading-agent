using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.EntityConfigurations;

internal sealed class PageRowConfiguration : IEntityTypeConfiguration<PageRow>
{
    public void Configure(EntityTypeBuilder<PageRow> builder)
    {
        builder.ToTable("history_pages");
        builder.HasKey(x => new { x.RunId, x.FilterKey, x.CursorKey });
        builder.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
    }
}
