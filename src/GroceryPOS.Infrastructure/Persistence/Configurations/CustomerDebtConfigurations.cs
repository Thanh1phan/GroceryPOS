using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Shifts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static GroceryPOS.Infrastructure.Persistence.Configurations.ConfigurationExtensions;

namespace GroceryPOS.Infrastructure.Persistence.Configurations;

internal sealed class CustomerPaymentConfiguration : IEntityTypeConfiguration<CustomerPayment>
{
    public void Configure(EntityTypeBuilder<CustomerPayment> builder)
    {
        builder.ToTable("CustomerPayments");
        builder.HasDocumentCode();
        builder.Property(p => p.Reference).HasMaxLength(50);
        builder.Property(p => p.Note).HasMaxLength(500);
        builder.Property(p => p.CancelReason).HasMaxLength(500);
        builder.References<CustomerPayment, Customer>(p => p.CustomerId);
        builder.References<CustomerPayment, User>(p => p.UserId);
        builder.References<CustomerPayment, User>(p => p.CancelledById);
        builder.References<CustomerPayment, Shift>(p => p.ShiftId);
        builder.HasIndex(p => new { p.CustomerId, p.PaidAt });
        builder.HasIndex(p => p.PaidAt);
    }
}

internal sealed class CustomerDebtTransactionConfiguration : IEntityTypeConfiguration<CustomerDebtTransaction>
{
    public void Configure(EntityTypeBuilder<CustomerDebtTransaction> builder)
    {
        builder.ToTable("CustomerDebtTransactions");
        builder.Property(t => t.DocumentCode).HasMaxLength(CodeLength);
        builder.Property(t => t.Note).HasMaxLength(500);
        builder.References<CustomerDebtTransaction, Customer>(t => t.CustomerId);
        builder.References<CustomerDebtTransaction, User>(t => t.UserId);
        builder.HasIndex(t => new { t.CustomerId, t.OccurredAt });
    }
}
