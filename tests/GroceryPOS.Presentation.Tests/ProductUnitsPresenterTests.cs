using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;

namespace GroceryPOS.Presentation.Tests;

internal sealed class FakeProductUnitService : IProductUnitService
{
    public Dictionary<int, ProductUnitsDto> Items { get; } = new();
    public Error? FailWith { get; set; }
    public List<IReadOnlyList<ProductUnitInput>> Saved { get; } = new();

    public Task<Result<ProductUnitsDto>> GetAsync(int productId, CancellationToken cancellationToken = default) =>
        Task.FromResult(FailWith is { } e ? Result.Failure<ProductUnitsDto>(e) : Result.Success(Items[productId]));

    public Task<Result<ProductUnitsDto>> SaveAsync(int productId, IReadOnlyList<ProductUnitInput> units, CancellationToken cancellationToken = default)
    {
        Saved.Add(units);
        return Task.FromResult(FailWith is { } e ? Result.Failure<ProductUnitsDto>(e) : Result.Success(Items[productId] with { Units = units }));
    }
}

public sealed class ProductUnitsPresenterTests
{
    private sealed class FakeUnitsView : RecordingView, IProductUnitsView
    {
        public List<ProductUnitRow> Typed { get; set; } = new();
        public List<(int, ProductUnitField)> Focused { get; } = new();

        public IReadOnlyList<ProductUnitRow> Rows => Typed;

        public void FocusCell(int row, ProductUnitField field) => Focused.Add((row, field));
    }

    private static readonly ProductUnitsDto Beer =
        new(7, "BIA01", "Bia Tiger", "lon", 12_500, 15_000, [new("thùng", 24, 340_000, "BEER-CASE")]);

    private static (TestHost Host, ProductUnitsPresenter Presenter, FakeUnitsView View) Create(params string[] permissions)
    {
        var host = new TestHost(permissions);
        host.ProductUnits.Items[7] = Beer;
        var presenter = host.Get<ProductUnitsPresenter>().For(Beer);
        var view = new FakeUnitsView { Typed = presenter.InitialRows.ToList() };
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Opens_with_the_saved_units_and_empty_rows()
    {
        var (host, presenter, _) = Create(Permissions.PricesChange);
        using var _h = host;

        Assert.True(presenter.CanChangePrice);
        Assert.Equal(ProductUnitsPresenter.RowCount, presenter.InitialRows.Count);
        Assert.Equal(new ProductUnitRow("thùng", 24, 340_000, "BEER-CASE"), presenter.InitialRows[0]);
        Assert.True(presenter.InitialRows[1].IsEmpty);
    }

    [Fact]
    public void Summary_compares_each_pack_with_its_pieces()
    {
        var (host, presenter, _) = Create();
        using var _h = host;

        var (text, tone) = presenter.Summary(presenter.InitialRows);
        Assert.Equal("1 thùng = 24 lon · 14.167 ₫/lon (rẻ hơn 5,6% so với mua lẻ) · lãi 40.000 ₫", text);
        Assert.Equal(Tone.Muted, tone);

        Assert.Equal(Tone.Warning, presenter.Summary([new("lốc", 6, 95_000, "")]).Tone);
        Assert.Equal(Tone.Danger, presenter.Summary([new("lốc", 6, 75_000, ""), new("thùng", 24, 400_000, "")]).Tone);
        Assert.StartsWith("Ví dụ", presenter.Summary([ProductUnitRow.Empty]).Text);
    }

    [Fact]
    public async Task Save_skips_empty_rows_and_trims()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        view.Typed = [view.Typed[0], ProductUnitRow.Empty, new(" lốc ", 6, 88_000, "  ")];

        Assert.Null(await presenter.SaveAsync());

        Assert.Equal([Beer.Units[0], new ProductUnitInput("lốc", 6, 88_000)], Assert.Single(host.ProductUnits.Saved));
        Assert.Empty(view.Questions);
    }

    [Theory]
    [InlineData("", 6, 1, "", ProductUnitField.Name)]
    [InlineData("lốc", 1, 1, "", ProductUnitField.Factor)]
    [InlineData("lốc", 6, 0, "", ProductUnitField.SellPrice)]
    [InlineData("lốc", 6, 1, "8934673000011", ProductUnitField.Barcode)]
    public async Task An_incomplete_row_is_named_and_focused(string name, int factor, int price, string barcode, ProductUnitField field)
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        view.Typed[1] = new(name, factor, price, barcode);

        Assert.StartsWith("Dòng 2: ", await presenter.SaveAsync());
        Assert.Equal([(1, field)], view.Focused);
        Assert.Empty(host.ProductUnits.Saved);
    }

    [Fact]
    public async Task Asks_before_saving_a_loss_or_a_pack_dearer_than_its_pieces()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        view.ConfirmAnswer = false;
        view.Typed[1] = new("lốc", 6, 75_000, "");
        Assert.Equal(string.Empty, await presenter.SaveAsync());
        Assert.Contains("giá vốn", Assert.Single(view.DangerQuestions));
        Assert.Equal([(1, ProductUnitField.SellPrice)], view.Focused);

        view.ConfirmAnswer = true;
        view.Typed[1] = new("lốc", 6, 95_000, "");
        Assert.Null(await presenter.SaveAsync());
        Assert.Contains("đắt hơn", view.Questions[^1]);
        Assert.Single(view.DangerQuestions);
    }

    [Fact]
    public async Task Service_errors_go_to_the_banner()
    {
        var (host, presenter, _) = Create();
        using var _h = host;
        host.ProductUnits.FailWith = ProductErrors.PriceChangeNotAllowed;

        Assert.Equal(ProductErrors.PriceChangeNotAllowed.Message, await presenter.SaveAsync());
    }

    // ---- The same product at the counter ---------------------------------------------------------

    private static readonly PosProductDto BeerCan = new(7, "BIA01", "BEER-CAN", "Bia Tiger", "lon", 15_000, 10, 30, false, 1,
        new PosUnitList([new("lon", 1, "BEER-CAN", 15_000), new("lốc", 6, null, 88_000), new("thùng", 24, "BEER-CASE", 340_000)]));

    private static PosProductDto BeerCase => BeerCan.InUnit("thùng")!;

    [Fact]
    public void Units_cycle_and_survive_a_reread()
    {
        Assert.Equal("lốc", BeerCan.NextUnit().Unit);
        Assert.Equal("thùng", BeerCan.NextUnit().NextUnit().Unit);
        Assert.Equal(BeerCan, BeerCase.NextUnit());

        Assert.Equal(BeerCase, BeerCase.SameUnitOf(BeerCan));
        Assert.Null(BeerCase.SameUnitOf(BeerCan with { Units = null }));
        Assert.Null(BeerCan.InUnit("thùng", 20));
    }

    [Fact]
    public async Task Price_check_keeps_the_scanned_unit_when_adding()
    {
        using var host = new TestHost();
        host.PosLookup.ByCode["BEER-CASE"] = BeerCase;
        host.PosLookup.ByCode["BIA01"] = BeerCan; // re-read by product code gives the base unit
        var presenter = host.Get<PriceCheckPresenter>().For(allowAdd: true);
        presenter.Attach(new PriceView());

        await presenter.CheckAsync("2*BEER-CASE");
        Assert.Contains("/ thùng", presenter.Card.Details);
        Assert.Contains("1 lon: 15.000 ₫ · 1 lốc (6 lon): 88.000 ₫", presenter.Card.Details);
        Assert.Equal("Không đủ · chỉ còn 30 lon", presenter.Card.Stock); // 48 lon asked

        Assert.True(await presenter.AddAsync());
        Assert.Equal(new PriceCheckPick(BeerCase, 2), presenter.Selected);
    }

    [Fact]
    public async Task Price_check_refuses_a_unit_changed_meanwhile()
    {
        using var host = new TestHost();
        host.PosLookup.ByCode["BEER-CASE"] = BeerCase;
        host.PosLookup.ByCode["BIA01"] = BeerCan with { Units = null };
        var presenter = host.Get<PriceCheckPresenter>().For(allowAdd: true);
        presenter.Attach(new PriceView());
        await presenter.CheckAsync("BEER-CASE");

        Assert.False(await presenter.AddAsync());
        Assert.Contains("thùng", presenter.Card.Name);
        Assert.Null(presenter.Selected);
    }

    private sealed class PriceView : RecordingView, IPriceCheckView
    {
        public void Render()
        {
        }

        public void SelectScan()
        {
        }
    }

    [Fact]
    public void Status_texts_name_the_unit()
    {
        var cart = new PosCart();
        var line = cart.Add(BeerCan);
        Assert.Equal(("Đã thêm Bia Tiger × 1 – 15.000 ₫ · Ctrl+U bán theo lốc", Tone.Success), PosTexts.Added(line));

        line = cart.ChangeUnit(line, "thùng");
        Assert.Equal(("Bia Tiger: 1 thùng (= 24 lon) – 340.000 ₫", Tone.Success), PosTexts.UnitChanged(line, false));
        Assert.Equal("1 thùng × 340.000 ₫", CustomerDisplayState.FromCart(cart, "Tạp hóa").Lines[0].Detail);

        cart.SetQuantity(line, 2);
        Assert.Contains("còn 30 lon", PosTexts.Added(line).Text);
    }
}
