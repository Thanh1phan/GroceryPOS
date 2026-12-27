using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Promotions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static GroceryPOS.Infrastructure.Persistence.Configurations.ConfigurationExtensions;

namespace GroceryPOS.Infrastructure.Persistence.Configurations;

internal sealed class PromotionConfiguration : IEntityTypeConfiguration<Promotion>
{
    public void Configure(EntityTypeBuilder<Promotion> builder)
    {
        builder.ToTable("Promotions");
        builder.HasDocumentCode();
        builder.Property(p => p.Name).HasMaxLength(Promotion.NameMaxLength).IsRequired();
        builder.Property(p => p.StoppedBy).HasMaxLength(UserLength);
        builder.ComplexProperty(p => p.Schedule, s =>
        {
            s.IsRequired();
            s.Property(x => x.StartDate).HasColumnName("StartDate");
            s.Property(x => x.EndDate).HasColumnName("EndDate");
            s.Property(x => x.Days).HasColumnName("Days");
            s.Property(x => x.StartTime).HasColumnName("StartTime");
            s.Property(x => x.EndTime).HasColumnName("EndTime");
        });
        builder.HasMany(p => p.Items).WithOne().HasForeignKey(i => i.PromotionId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
        builder.Ignore(p => p.IsStopped);
        builder.HasAuditColumns();
    }
}

internal sealed class PromotionItemConfiguration : IEntityTypeConfiguration<PromotionItem>
{
    public void Configure(EntityTypeBuilder<PromotionItem> builder)
    {
        builder.ToTable("PromotionItems");
        builder.References<PromotionItem, Product>(i => i.ProductId);
        builder.HasIndex(i => i.ProductId);
    }
}
