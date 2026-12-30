using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static GroceryPOS.Infrastructure.Persistence.Configurations.ConfigurationExtensions;

namespace GroceryPOS.Infrastructure.Persistence.Configurations;

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("StockMovements");
        builder.HasOne(m => m.Product).WithMany().HasForeignKey(m => m.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.References<StockMovement, User>(m => m.UserId);
        builder.Property(m => m.ReferenceCode).HasMaxLength(CodeLength);
        builder.HasIndex(m => new { m.ProductId, m.Timestamp });
        builder.HasIndex(m => m.ReferenceCode);
        builder.HasMany(m => m.Lots).WithOne().HasForeignKey(a => a.StockMovementId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(m => m.Lots).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class StockLotConfiguration : IEntityTypeConfiguration<StockLot>
{
    public void Configure(EntityTypeBuilder<StockLot> builder)
    {
        builder.ToTable("StockLots");
        builder.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(l => l.LotNumber).HasMaxLength(StockLot.LotNumberLength);
        builder.Property(l => l.ReferenceCode).HasMaxLength(CodeLength);
        builder.HasIndex(l => new { l.ProductId, l.Quantity });
        builder.HasIndex(l => l.ExpiryDate);
        builder.HasIndex(l => l.ReferenceCode);
    }
}

internal sealed class StockMovementLotConfiguration : IEntityTypeConfiguration<StockMovementLot>
{
    public void Configure(EntityTypeBuilder<StockMovementLot> builder)
    {
        builder.ToTable("StockMovementLots");
        builder.HasOne(a => a.Lot).WithMany().HasForeignKey(a => a.StockLotId).OnDelete(DeleteBehavior.Restrict);
    }
}
