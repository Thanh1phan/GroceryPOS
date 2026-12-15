using GroceryPOS.Application.Common;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Sales.Receipts;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Presentation.Tests;

internal sealed class FakePosLookupService : IPosLookupService
{
    /// <summary>Products found by barcode or code (case-insensitive).</summary>
    public Dictionary<string, PosProductDto> ByCode { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Products a name search can find.</summary>
    public List<PosProductDto> Catalog { get; } = new();

    public Dictionary<string, Customer> CustomersByPhone { get; } = new();
    public List<string> Calls { get; } = new();

    /// <summary>Awaited inside <see cref="FindForScanAsync"/> for the given input (to overlap scans).</summary>
    public Dictionary<string, Func<Task>> BeforeScanReturns { get; } = new(StringComparer.OrdinalIgnoreCase);

    public async Task<Result<PosProductDto>> FindForScanAsync(string input, CancellationToken cancellationToken = default)
    {
        Calls.Add($"scan:{input}");
        if (BeforeScanReturns.TryGetValue(input, out var wait))
        {
            await wait();
        }

        return ByCode.TryGetValue(input, out var product)
            ? Result.Success(product)
            : Result.Failure<PosProductDto>(Error.NotFound($"Không tìm thấy sản phẩm có mã \"{input}\"."));
    }

    /// <summary>Awaited inside <see cref="SearchAsync"/> for the given term (to overlap searches).</summary>
    public Dictionary<string, Func<Task>> BeforeSearchReturns { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When set, <see cref="SearchAsync"/> throws it (database unreachable).</summary>
    public Exception? SearchThrows { get; set; }

    public async Task<IReadOnlyList<PosProductDto>> SearchAsync(string term, int take = 20, CancellationToken cancellationToken = default)
    {
        Calls.Add($"search:{term}");
        if (BeforeSearchReturns.TryGetValue(term, out var wait))
        {
            await wait();
        }

        if (SearchThrows is { } ex)
        {
            throw ex;
        }

        return Catalog
            .Where(p => p.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                        || p.Code.Equals(term, StringComparison.OrdinalIgnoreCase))
            .Take(take)
            .ToList();
    }

    public Task<Result<Customer>> FindCustomerByPhoneAsync(string phone, CancellationToken cancellationToken = default)
    {
        Calls.Add($"phone:{phone}");
        return Task.FromResult(CustomersByPhone.TryGetValue(phone, out var customer)
            ? Result.Success(customer)
            : Result.Failure<Customer>(Error.NotFound("Không tìm thấy khách hàng với số điện thoại này.")));
    }
}

internal sealed class FakeCheckoutService : ICheckoutService
{
    public List<CheckoutRequest> Requests { get; } = new();
    public Error? FailWith { get; set; }
    public int PointsEarned { get; set; }

    /// <summary>What the customer owed before the sale (for the reported balance).</summary>
    public decimal DebtBefore { get; set; }
    public List<LowStockAlert> LowStock { get; } = new();

    public Task<Result<CheckoutReceipt>> CheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        if (FailWith is { } e)
        {
            return Task.FromResult(Result.Failure<CheckoutReceipt>(e));
        }

        var paid = request.Payments.Sum(p => p.Amount);
        var code = $"HD261128-{Requests.Count:0000}";
        return Task.FromResult(Result.Success(new CheckoutReceipt(
            Requests.Count, code, DateTimeOffset.UnixEpoch, Total, paid, Math.Max(0, paid - Total), 0, 0,
            PointsEarned, request.PointsToRedeem, null, LowStock.ToList(),
            request.OnAccountAmount, request.OnAccountAmount > 0 ? DebtBefore + request.OnAccountAmount : null)));
    }

    /// <summary>The total the fake reports (tests set it to the cart total).</summary>
    public decimal Total { get; set; }

    public Task<Result> VoidAsync(int saleId, string reason, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class FakeReceiptService : IReceiptService
{
    public List<string> Calls { get; } = new();
    public Error? FailWith { get; set; }

    public Task<Result<ReceiptData>> GetForSaleAsync(int saleId, CancellationToken cancellationToken = default)
    {
        Calls.Add($"sale:{saleId}");
        return Task.FromResult(FailWith is { } e ? Result.Failure<ReceiptData>(e) : Result.Success(Receipt($"#{saleId}", false)));
    }

    public Task<Result<ReceiptData>> ReprintAsync(string invoiceCode, CancellationToken cancellationToken = default)
    {
        Calls.Add($"reprint:{invoiceCode}");
        return Task.FromResult(FailWith is { } e ? Result.Failure<ReceiptData>(e) : Result.Success(Receipt(invoiceCode, true)));
    }

    private static ReceiptData Receipt(string code, bool reprint) => new(
        StoreProfile.Default, code, DateTimeOffset.UnixEpoch, "Thu ngân An", SaleStatus.Completed, [], 0, 0, null, 0, 0, 0,
        [], 0, 0, [], null, null, reprint);
}

internal sealed class FakeParkedOrderService : IParkedOrderService
{
    private readonly List<(ParkedOrder Order, List<(PosProductDto Product, decimal Quantity)> Lines)> _orders = new();

    public List<string> Calls { get; } = new();
    public Error? FailParkWith { get; set; }
    public List<string> ResumeNotices { get; } = new();

    public int Count => _orders.Count;

    public Task<Result<ParkedOrder>> ParkAsync(PosCart cart, string? label = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"park:{label ?? "<auto>"}");
        if (FailParkWith is { } e)
        {
            return Task.FromResult(Result.Failure<ParkedOrder>(e));
        }

        var order = new ParkedOrder(
            Guid.NewGuid(), label ?? $"Đơn {_orders.Count + 1}", DateTimeOffset.UnixEpoch, 1, "Thu ngân An", [],
            cart.Customer?.Id, cart.Customer?.Name, cart.Customer?.Phone, cart.InvoiceDiscount, cart.Note, cart.Total);
        _orders.Add((order, cart.Lines.Select(l => (l.Product, l.Quantity)).ToList()));
        cart.Clear();
        return Task.FromResult(Result.Success(order));
    }

    /// <summary>Thrown by <see cref="ListAsync"/> (e.g. an unreadable parked-orders file).</summary>
    public Exception? ListThrows { get; set; }

    /// <summary>Errors <see cref="DiscardAsync"/> returns for given orders.</summary>
    public Dictionary<Guid, Error> DiscardErrors { get; } = new();

    /// <summary>Adds a parked order directly (with its own time and label).</summary>
    public ParkedOrder Add(string label, DateTimeOffset parkedAt, int lines = 1, decimal total = 10_000, string? customer = null)
    {
        var order = new ParkedOrder(
            Guid.NewGuid(), label, parkedAt, 1, "Thu ngân An",
            Enumerable.Range(1, lines).Select(i => new ParkedLine(i, $"SP{i:00}", $"Sản phẩm {i}", "cái", 5_000, 1, null)).ToList(),
            null, customer, null, null, null, total);
        _orders.Add((order, new List<(PosProductDto Product, decimal Quantity)>()));
        return order;
    }

    public Task<IReadOnlyList<ParkedOrder>> ListAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("list");
        if (ListThrows is { } ex)
        {
            return Task.FromException<IReadOnlyList<ParkedOrder>>(ex);
        }

        IReadOnlyList<ParkedOrder> list = _orders.Select(o => o.Order).ToList();
        return Task.FromResult(list);
    }

    public Guid IdAt(int index) => _orders[index].Order.Id;

    public Task<Result<ParkedOrderResume>> ResumeAsync(Guid id, PosCart cart, CancellationToken cancellationToken = default)
    {
        Calls.Add("resume");
        var index = _orders.FindIndex(o => o.Order.Id == id);
        if (index < 0)
        {
            return Task.FromResult(Result.Failure<ParkedOrderResume>(Error.NotFound("Đơn tạm không còn.")));
        }

        var (order, lines) = _orders[index];
        _orders.RemoveAt(index);
        cart.Clear();
        foreach (var (product, quantity) in lines)
        {
            cart.Add(product, quantity);
        }

        return Task.FromResult(Result.Success(new ParkedOrderResume(order, lines.Count, ResumeNotices.ToList())));
    }

    public Task<Result> DiscardAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Calls.Add($"discard:{_orders.Find(o => o.Order.Id == id).Order?.Label}");
        if (DiscardErrors.TryGetValue(id, out var error))
        {
            return Task.FromResult(Result.Failure(error));
        }

        return Task.FromResult(_orders.RemoveAll(o => o.Order.Id == id) > 0
            ? Result.Success()
            : Result.Failure(Error.NotFound("Đơn lưu tạm không còn (có thể đã được gọi lại hoặc xóa).")));
    }
}
