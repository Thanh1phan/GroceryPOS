using GroceryPOS.Application.Catalog.Labels;
using GroceryPOS.Application.Common;
using GroceryPOS.Domain.Catalog;

namespace GroceryPOS.Presentation.Tests;

/// <summary>Label products kept in memory; in-store codes handed out like the real service (20… after the highest).</summary>
internal sealed class FakeBarcodeLabelService : IBarcodeLabelService
{
    public Dictionary<int, LabelProduct> Products { get; } = new();
    public Error? FailWith { get; set; }

    /// <summary>Fails only the assignment (reads still work).</summary>
    public Error? AssignFailWith { get; set; }
    public List<string> Calls { get; } = new();

    /// <summary>Runs before the products are read (e.g. a price changed on another machine meanwhile).</summary>
    public Action? BeforeRead { get; set; }

    public void Add(params LabelProduct[] products)
    {
        foreach (var product in products)
        {
            Products[product.Id] = product;
        }
    }

    public Task<Result<IReadOnlyList<LabelProduct>>> GetProductsAsync(IReadOnlyCollection<int> productIds, CancellationToken cancellationToken = default)
    {
        Calls.Add($"get:{string.Join(",", productIds)}");
        BeforeRead?.Invoke();
        if (FailWith is { } error)
        {
            return Task.FromResult<Result<IReadOnlyList<LabelProduct>>>(error);
        }

        IReadOnlyList<LabelProduct> found = productIds.Distinct().Where(Products.ContainsKey).Select(id => Products[id]).ToList();
        return Task.FromResult(Result.Success(found));
    }

    public Task<Result<LabelProduct>> FindAsync(string input, CancellationToken cancellationToken = default)
    {
        Calls.Add($"find:{input}");
        if (FailWith is { } error)
        {
            return Task.FromResult<Result<LabelProduct>>(error);
        }

        var product = Products.Values.FirstOrDefault(p => p.Barcode == input || string.Equals(p.Code, input, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<Result<LabelProduct>>(product is null ? Error.NotFound($"Không tìm thấy sản phẩm \"{input}\".") : product);
    }

    public Task<Result<IReadOnlyList<LabelProduct>>> ListWithoutBarcodeAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("without");
        IReadOnlyList<LabelProduct> items = Products.Values.Where(p => p.IsActive && p.Barcode is null).OrderBy(p => p.Name).ToList();
        return Task.FromResult(FailWith is { } error ? (Result<IReadOnlyList<LabelProduct>>)error : Result.Success(items));
    }

    public Task<Result<string>> SuggestInStoreBarcodeAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("suggest");
        if (FailWith is { } error)
        {
            return Task.FromResult<Result<string>>(error);
        }

        return Task.FromResult<Result<string>>(InStoreBarcode.Next(Products.Values.Select(p => p.Barcode))[0]);
    }

    public Task<Result<IReadOnlyList<AssignedBarcode>>> AssignInStoreBarcodesAsync(IReadOnlyCollection<int> productIds, CancellationToken cancellationToken = default)
    {
        Calls.Add($"assign:{string.Join(",", productIds)}");
        if ((FailWith ?? AssignFailWith) is { } error)
        {
            return Task.FromResult<Result<IReadOnlyList<AssignedBarcode>>>(error);
        }

        var targets = productIds.Where(id => Products.TryGetValue(id, out var p) && p.Barcode is null).ToList();
        var codes = targets.Count == 0 ? [] : InStoreBarcode.Next(Products.Values.Select(p => p.Barcode), targets.Count);
        var assigned = new List<AssignedBarcode>();
        for (var i = 0; i < targets.Count; i++)
        {
            Products[targets[i]] = Products[targets[i]] with { Barcode = codes[i] };
            assigned.Add(new AssignedBarcode(targets[i], Products[targets[i]].Name, codes[i]));
        }

        return Task.FromResult(Result.Success<IReadOnlyList<AssignedBarcode>>(assigned));
    }
}
