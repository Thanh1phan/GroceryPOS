using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Partners;

public sealed class Customer : AuditableEntity
{
    private Customer()
    {
    }

    public Customer(string code, string name, string? phone = null)
    {
        Code = Guard.NotEmpty(code, "customer.code", "Mã khách hàng không được để trống", 32).ToUpperInvariant();
        Update(name, phone, email: null, address: null);
        IsActive = true;
    }

    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public string? Address { get; private set; }
    public int LoyaltyPoints { get; private set; }
    public decimal TotalSpent { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>Hạn mức ghi nợ: the most this customer may owe the store. 0 = không cho bán ghi nợ.</summary>
    public decimal CreditLimit { get; private set; }

    /// <summary>Công nợ phải thu: what the customer currently owes. Changed only through <see cref="CustomerDebtTransaction"/>.</summary>
    public decimal DebtBalance { get; private set; }

    /// <summary>True when the store sells to this customer on account (ghi sổ).</summary>
    public bool AllowsCredit => CreditLimit > 0;

    /// <summary>How much more can be put on account before the limit is reached.</summary>
    public decimal AvailableCredit => Math.Max(0, CreditLimit - DebtBalance);

    public void Update(string name, string? phone, string? email, string? address)
    {
        Name = Guard.NotEmpty(name, "customer.name", "Tên khách hàng không được để trống", 200);
        Phone = PhoneNumber.NormalizeOptional(phone);
        Email = Guard.Optional(email, 100);
        Address = Guard.Optional(address);
    }

    /// <summary>Records a completed purchase and awards points; returns the points earned.</summary>
    public int RecordPurchase(decimal paidAmount, LoyaltyPolicy policy)
    {
        Guard.NotNegative(paidAmount, "customer.purchase", "Số tiền mua hàng không hợp lệ.");
        TotalSpent += paidAmount;
        var earned = policy.PointsFor(paidAmount);
        LoyaltyPoints += earned;
        return earned;
    }

    /// <summary>Redeems points for a discount; returns the VND value.</summary>
    public decimal RedeemPoints(int points, LoyaltyPolicy policy)
    {
        if (points <= 0)
        {
            throw new DomainException("customer.points", "Số điểm đổi phải lớn hơn 0.");
        }

        if (points > LoyaltyPoints)
        {
            throw new DomainException("customer.points", $"Khách hàng chỉ có {LoyaltyPoints} điểm.");
        }

        LoyaltyPoints -= points;
        return policy.ValueOf(points);
    }

    /// <summary>Reverses points for a returned purchase (never below zero).</summary>
    public void ReversePurchase(decimal refundedAmount, LoyaltyPolicy policy)
    {
        TotalSpent = Math.Max(0, TotalSpent - refundedAmount);
        LoyaltyPoints = Math.Max(0, LoyaltyPoints - policy.PointsFor(refundedAmount));
    }

    /// <summary>
    /// Undoes a voided sale exactly: removes the spend and the points it earned, and gives back
    /// the points that were redeemed on it. The balance never drops below zero.
    /// </summary>
    public void ReverseSale(decimal paidAmount, int pointsEarned, int pointsRedeemed)
    {
        if (pointsEarned < 0 || pointsRedeemed < 0)
        {
            throw new DomainException("customer.points", "Số điểm không hợp lệ.");
        }

        TotalSpent = Math.Max(0, TotalSpent - Math.Max(0, paidAmount));
        LoyaltyPoints = Math.Max(0, LoyaltyPoints - pointsEarned) + pointsRedeemed;
    }

    /// <summary>
    /// Sets the credit limit (0 turns selling on account off). Lowering it below the current debt is allowed –
    /// it only blocks new sales on account until the customer pays down.
    /// </summary>
    public void SetCreditLimit(decimal limit)
    {
        if (limit < 0 || limit != Money.Round(limit))
        {
            throw new DomainException("customer.credit_limit", "Hạn mức ghi nợ phải là số tiền nguyên đồng, không âm.");
        }

        CreditLimit = limit;
    }

    /// <summary>Checks that <paramref name="amount"/> may be put on this customer's account, without changing anything.</summary>
    public void EnsureCanCharge(decimal amount)
    {
        if (amount <= 0 || amount != Money.Round(amount))
        {
            throw new DomainException("customer.credit", "Số tiền ghi nợ phải là số nguyên đồng lớn hơn 0.");
        }

        if (!IsActive)
        {
            throw new DomainException("customer.credit", $"Khách hàng \"{Name}\" đã ngừng hoạt động, không thể ghi nợ.");
        }

        if (!AllowsCredit)
        {
            throw new DomainException(
                "customer.credit",
                $"Khách hàng \"{Name}\" chưa được phép mua ghi nợ. Đặt hạn mức ghi nợ ở màn hình Khách hàng.");
        }

        if (DebtBalance + amount > CreditLimit)
        {
            throw new DomainException(
                "customer.credit_limit",
                $"Vượt hạn mức ghi nợ: khách đang nợ {Money.Format(DebtBalance)} / hạn mức {Money.Format(CreditLimit)}, " +
                $"chỉ được ghi nợ thêm {Money.Format(AvailableCredit)}.");
        }
    }

    /// <summary>Applies a debt change; only <see cref="CustomerDebtTransaction"/> calls this, so every change is journaled.</summary>
    internal void ChangeDebt(decimal delta)
    {
        if (DebtBalance + delta < 0)
        {
            throw new DomainException("customer.debt", $"Số tiền vượt quá công nợ hiện tại ({Money.Format(DebtBalance)}).");
        }

        DebtBalance += delta;
    }

    public void Activate() => IsActive = true;

    public void Deactivate() => IsActive = false;
}
