using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Partners;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Purchasing;

namespace GroceryPOS.Presentation.Tests;

/// <summary>Trả hàng nhà cung cấp editor.</summary>
public sealed class SupplierReturnEditorPresenterTests
{
    private sealed class FakeReturnEditorView : RecordingView, ISupplierReturnEditorView
    {
        public SupplierReturnSheetLine? SelectedLine { get; set; }
        public SupplierReturnLineEdit Input { get; set; } = new(0, 0);
        public List<(string Text, Tone Tone)> Messages { get; } = new();
        public List<string> PriceErrors { get; } = new();
        public List<string?> ReceiptErrors { get; } = new();
        public List<string> Focus { get; } = new();
        public int Beeps { get; private set; }
        public int HeaderRenders { get; private set; }
        public int TotalsRenders { get; private set; }
        public bool Closed { get; private set; }
        public StockItem? PickAnswer { get; set; }
        public IReadOnlyList<StockItem>? PickChoices { get; private set; }

        public (string Text, Tone Tone) LastMessage => Messages[^1];

        public void RenderHeader() => HeaderRenders++;

        public void RenderLines(SupplierReturnSheetLine? select = null)
        {
            if (select is not null)
            {
                SelectedLine = select;
            }

            RenderTotals();
        }

        public void RenderTotals() => TotalsRenders++;

        public SupplierReturnLineEdit ReadLineInput() => Input;

        public void ShowPriceError(string message) => PriceErrors.Add(message);

        public void ShowReceiptError(string? message) => ReceiptErrors.Add(message);

        public void ShowMessage(string message, Tone tone) => Messages.Add((message, tone));

        public void Beep() => Beeps++;

        public void FocusScan(bool clear) => Focus.Add(clear ? "scan(clear)" : "scan");

        public void FocusLineEditor() => Focus.Add("qty");

        public void FocusPrice() => Focus.Add("price");

        public void FocusGrid() => Focus.Add("grid");

        public StockItem? PickProduct(IReadOnlyList<StockItem> choices, string search)
        {
            PickChoices = choices;
            return PickAnswer;
        }

        public void SetBusy(bool busy)
        {
        }

        public void CloseEditor() => Closed = true;
    }

    private static readonly StockItem Milk = new(1, "SUA01", "8934673000017", "Sữa tươi 180ml", 1, "Sữa", "hộp", 40, 5, 7_200, 9_000, true);
    private static readonly StockItem Yogurt = new(2, "SC01", null, "Sữa chua", 1, "Sữa", "hộp", 10, 5, 5_000, 7_000, true);
    private static readonly StockItem Noodles = new(3, "MI01", null, "Mì Hảo Hảo", 2, "Mì", "gói", 100, 20, 3_500, 4_500, true);

    private static SupplierDto Vinamilk(decimal debt) => new(7, "NCC0007", "Vinamilk", null, null, null, null, null, debt, true);

    private static ReturnableReceiptDto Receipt(decimal debt = 195_000, decimal milkStock = 40, decimal milkReturned = 0) => new(
        11,
        "PN261201-0001",
        new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero),
        7,
        "Vinamilk",
        debt,
        [
            new ReturnableReceiptLineDto(1, "SUA01", "Sữa tươi 180ml", "hộp", 30, milkReturned, milkStock, 8_000),
            new ReturnableReceiptLineDto(2, "SC01", "Sữa chua", "hộp", 10, 0, 10, 5_500),
        ]);

    private static SupplierReturnReceipt Posted(CreateSupplierReturnRequest r, decimal debtAfter) => new(
        new SupplierReturnDto(
            5, "TN261202-0001", DateTimeOffset.UnixEpoch, r.SupplierId, "Vinamilk", "PN261201-0001", r.Reason, r.Note,
            100_000, r.RefundAmount, r.RefundAmount > 0 ? "Tiền mặt" : null, 100_000 - r.RefundAmount, 90_000, 10_000, []),
        debtAfter,
        new Dictionary<int, decimal>());

    private static (TestHost Host, SupplierReturnEditorPresenter Presenter, FakeReturnEditorView View) Open(decimal listedDebt = 195_000, decimal storedDebt = 195_000)
    {
        var host = new TestHost(Permissions.PurchasesManage);
        host.Inventory.Stock.AddRange([Milk, Yogurt, Noodles]);
        host.Suppliers.Items.Add(Vinamilk(storedDebt));
        host.SupplierReturns.Returnable[Receipt().Code] = Receipt(storedDebt);
        var presenter = host.Get<SupplierReturnEditorPresenter>().For([Milk, Yogurt, Noodles], [Vinamilk(listedDebt)]);
        var view = new FakeReturnEditorView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public async Task Opening_on_a_receipt_lists_its_lines_and_focuses_the_grid()
    {
        var (host, presenter, view) = Open();
        using var _host = host;

        await presenter.StartAsync(receiptCode: "pn261201-0001");

        var sheet = presenter.Sheet!;
        Assert.True(presenter.IsAgainstReceipt);
        Assert.True(presenter.ShowReceiptColumns);
        Assert.Null(presenter.SelectedSupplierId);
        Assert.Equal(2, sheet.Lines.Count);
        Assert.Equal($"Theo phiếu nhập PN261201-0001 ngày 01/12/2026 · Vinamilk · công nợ hiện tại {Vnd.Format(195_000)}", presenter.ModeInfo);
        Assert.Equal("grid", view.Focus[^1]);
        Assert.Null(view.ReceiptErrors.Single());
        Assert.Equal(Tone.Muted, presenter.Status.Tone); // nothing picked yet
        Assert.False(presenter.CanSubmit);
    }

    [Fact]
    public async Task Unknown_receipt_beeps_and_marks_the_box()
    {
        var (host, presenter, view) = Open();
        using var _host = host;

        await presenter.LoadReceiptAsync("PN000");

        Assert.Null(presenter.Sheet);
        Assert.Equal(1, view.Beeps);
        Assert.Equal("Không tìm thấy phiếu nhập.", view.ReceiptErrors.Single());
        Assert.False(presenter.CanScan);
    }

    [Fact]
    public async Task Free_return_starts_from_todays_debt_not_the_list()
    {
        // The list was loaded at 195.000; a phiếu chi brought it to 120.000 since.
        var (host, presenter, view) = Open(listedDebt: 195_000, storedDebt: 120_000);
        using var _host = host;

        await presenter.StartAsync(supplierId: 7);

        Assert.False(presenter.IsAgainstReceipt);
        Assert.False(presenter.ShowReceiptColumns);
        Assert.Equal(7, presenter.SelectedSupplierId);
        Assert.Equal(120_000m, presenter.Sheet!.SupplierDebt);
        Assert.Contains($"Công nợ đã cập nhật: {Vnd.Format(120_000)}", view.LastMessage.Text);
        Assert.Equal("scan(clear)", view.Focus[^1]);
    }

    [Fact]
    public async Task Scan_and_line_editor_cap_quantity_and_mark_a_price_above_the_receipt()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.StartAsync(receiptCode: "PN261201-0001");

        presenter.Scan("3*8934673000017");
        var milk = presenter.Sheet!.LineOf(1);
        Assert.Equal(3m, milk.Quantity);
        Assert.Same(milk, view.SelectedLine);
        Assert.Equal("scan(clear)", view.Focus[^1]);

        presenter.Scan("MI01");
        Assert.Equal(1, view.Beeps);
        Assert.Equal(Tone.Danger, view.LastMessage.Tone);
        Assert.Contains("không có trong phiếu nhập", view.LastMessage.Text);

        view.SelectedLine = milk;
        view.Input = new SupplierReturnLineEdit(5, 8_500);
        Assert.False(presenter.ApplyLine(nextToPrice: false));
        Assert.Equal($"Giá trả không được cao hơn giá nhập {Vnd.Format(8_000)}.", view.PriceErrors.Single());
        Assert.Equal(3m, milk.Quantity);

        view.Input = new SupplierReturnLineEdit(45, 7_500);
        Assert.True(presenter.ApplyLine(nextToPrice: true));
        Assert.Equal(30m, milk.Quantity);
        Assert.Equal(7_500m, milk.UnitPrice);
        Assert.Equal("\"Sữa tươi 180ml\" chỉ có thể trả tối đa 30 hộp.", view.LastMessage.Text);
        Assert.Equal("price", view.Focus[^1]);
    }

    [Fact]
    public async Task Keys_toggle_step_remove_and_return_all()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.StartAsync(receiptCode: "PN261201-0001");
        var sheet = presenter.Sheet!;
        view.SelectedLine = sheet.LineOf(2);

        presenter.ToggleSelected();
        Assert.Equal(10m, sheet.LineOf(2).Quantity);
        presenter.StepSelected(-1);
        Assert.Equal(9m, sheet.LineOf(2).Quantity);
        presenter.RemoveSelected();
        Assert.Equal(0m, sheet.LineOf(2).Quantity);
        Assert.Equal("Không trả Sữa chua.", view.LastMessage.Text);

        presenter.ReturnAll();
        Assert.Equal(40m, sheet.TotalQuantity);
        Assert.True(presenter.ShouldConfirmClose);
    }

    [Fact]
    public async Task Switching_with_picked_lines_asks_and_carries_the_reason_over()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.StartAsync(receiptCode: "PN261201-0001");
        presenter.Scan("SC01");
        presenter.SetReason("Giao sai hàng");
        presenter.SetRefundByCash(false);
        var first = presenter.Sheet;

        view.ConfirmAnswer = false;
        await presenter.StartFreeReturnAsync(7);
        Assert.Same(first, presenter.Sheet);
        Assert.Single(view.DangerQuestions);

        view.ConfirmAnswer = true;
        await presenter.StartFreeReturnAsync(7);
        Assert.NotSame(first, presenter.Sheet);
        Assert.Equal("Giao sai hàng", presenter.Sheet!.Reason);
        Assert.Equal(PaymentMethod.BankTransfer, presenter.Sheet.RefundMethod);
        Assert.Empty(presenter.Sheet.Lines);
    }

    [Fact]
    public async Task Search_offers_only_receipt_products_then_in_stock_ones()
    {
        var (host, presenter, view) = Open();
        using var _host = host;

        presenter.PickProduct(null);
        Assert.Equal(SupplierReturnEditorPresenter.NoSheetMessage, view.LastMessage.Text);

        await presenter.StartAsync(receiptCode: "PN261201-0001");
        view.PickAnswer = Yogurt;
        presenter.PickProduct("sữa");
        Assert.Equal([1, 2], view.PickChoices!.Select(p => p.ProductId));
        Assert.Equal(1m, presenter.Sheet!.LineOf(2).Quantity);
        Assert.Equal("qty", view.Focus[^1]);
    }

    [Fact]
    public async Task Blocked_return_says_why_and_reads_nothing()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.StartAsync(receiptCode: "PN261201-0001");
        presenter.Scan("SC01");
        var reads = host.SupplierReturns.ReturnableReads.Count;

        await presenter.SubmitAsync();

        Assert.Equal(("Vui lòng nhập lý do trả hàng.", Tone.Danger), view.LastMessage);
        Assert.Equal(reads, host.SupplierReturns.ReturnableReads.Count);
        Assert.Empty(view.Questions);
    }

    [Fact]
    public async Task Posts_with_the_debt_that_was_shown_and_closes_with_the_summary()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        host.SupplierReturns.OnCreate = r => Posted(r, 95_000);
        await presenter.StartAsync(receiptCode: "PN261201-0001");
        presenter.Scan("5*SUA01");
        presenter.SetReason("Hàng lỗi / hư hỏng");
        presenter.SetNote("Xe 51C-12345");
        Assert.Equal(Tone.Success, presenter.Status.Tone);

        await presenter.SubmitAsync();

        var request = host.SupplierReturns.Creates.Single();
        Assert.Equal(7, request.SupplierId);
        Assert.Equal(11, request.GoodsReceiptId);
        Assert.Equal(195_000m, request.ExpectedSupplierDebt);
        Assert.Equal("Xe 51C-12345", request.Note);
        Assert.Equal(new SupplierReturnLineInput(1, 5), request.Lines.Single());
        Assert.StartsWith("Trả 1 sản phẩm cho Vinamilk", view.Questions.Single());
        Assert.Equal("TN261202-0001", presenter.Posted!.Return.Code);
        Assert.Contains($"Công nợ còn lại với Vinamilk: {Vnd.Format(95_000)}", view.Infos.Single());
        Assert.True(view.Closed);
        Assert.False(presenter.ShouldConfirmClose);
    }

    [Fact]
    public async Task Stock_sold_meanwhile_lowers_the_pick_and_stops_before_confirming()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        host.SupplierReturns.OnCreate = r => Posted(r, 0);
        await presenter.StartAsync(receiptCode: "PN261201-0001");
        presenter.Scan("25*SUA01");
        presenter.SetReason("Hàng lỗi / hư hỏng");

        // The counter sold 22 cartons while the return was being prepared.
        host.SupplierReturns.Returnable["PN261201-0001"] = Receipt(milkStock: 18);
        host.Inventory.Stock[0] = Milk with { StockQuantity = 18 };
        await presenter.SubmitAsync();

        Assert.Empty(view.Questions);
        Assert.Empty(host.SupplierReturns.Creates);
        Assert.Equal(18m, presenter.Sheet!.LineOf(1).Quantity);
        Assert.Equal(Tone.Danger, view.LastMessage.Tone);
        Assert.StartsWith("Đã giảm số lượng trả ở 1 dòng", view.LastMessage.Text);

        // Second F9: nothing changed any more, posts the lowered quantity.
        await presenter.SubmitAsync();
        Assert.Equal(18m, host.SupplierReturns.Creates.Single().Lines.Single().Quantity);
        Assert.True(view.Closed);
    }

    [Fact]
    public async Task Debt_raised_meanwhile_changes_the_settlement_and_is_shown_for_review()
    {
        var (host, presenter, view) = Open(listedDebt: 20_000, storedDebt: 20_000);
        using var _host = host;
        host.SupplierReturns.OnCreate = r => Posted(r, 0);
        await presenter.StartAsync(receiptCode: "PN261201-0001");
        presenter.Scan("5*SUA01"); // 40.000: offset 20.000, refund 20.000
        presenter.SetReason("Hàng lỗi / hư hỏng");
        Assert.Equal(20_000m, presenter.Sheet!.RefundAmount);

        host.SupplierReturns.Returnable["PN261201-0001"] = Receipt(debt: 300_000);
        await presenter.SubmitAsync();

        Assert.Empty(view.Questions);
        Assert.Equal(Tone.Warning, view.LastMessage.Tone);
        Assert.Contains($"từ {Vnd.Format(20_000)} thành {Vnd.Format(300_000)}", view.LastMessage.Text);
        Assert.Equal(0m, presenter.Sheet.RefundAmount);
        Assert.Contains(Vnd.Format(300_000), presenter.ModeInfo);

        await presenter.SubmitAsync();
        Assert.Equal(300_000m, host.SupplierReturns.Creates.Single().ExpectedSupplierDebt);
        Assert.Equal(0m, host.SupplierReturns.Creates.Single().RefundAmount);
    }

    [Fact]
    public async Task Debt_change_without_effect_is_mentioned_in_the_confirmation()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        host.SupplierReturns.OnCreate = r => Posted(r, 0);
        await presenter.StartAsync(receiptCode: "PN261201-0001");
        presenter.Scan("SUA01");
        presenter.SetReason("Hàng lỗi / hư hỏng");

        host.SupplierReturns.Returnable["PN261201-0001"] = Receipt(debt: 250_000);
        await presenter.SubmitAsync();

        Assert.Contains($"Công nợ hiện tại đã cập nhật: {Vnd.Format(250_000)}", view.Questions.Single());
        Assert.Equal(250_000m, host.SupplierReturns.Creates.Single().ExpectedSupplierDebt);
    }

    [Fact]
    public async Task Refused_in_the_last_second_refreshes_and_stays_open()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.StartAsync(receiptCode: "PN261201-0001");
        presenter.Scan("SUA01");
        presenter.SetReason("Hàng lỗi / hư hỏng");
        host.SupplierReturns.OnCreate = r =>
        {
            // A phiếu chi lands between the check and the post.
            host.SupplierReturns.Returnable["PN261201-0001"] = Receipt(debt: 150_000);
            return SupplierDebtErrors.DebtChanged(r.ExpectedSupplierDebt!.Value, 150_000, "phiếu trả hàng");
        };

        await presenter.SubmitAsync();

        Assert.False(view.Closed);
        Assert.Null(presenter.Posted);
        Assert.Equal(150_000m, presenter.Sheet!.SupplierDebt);
        Assert.Equal(Tone.Danger, view.LastMessage.Tone);
        Assert.Contains("phiếu trả hàng", view.LastMessage.Text);
    }

    [Fact]
    public async Task Stock_list_unavailable_still_posts_and_leaves_checks_to_the_service()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        host.SupplierReturns.OnCreate = r => Posted(r, 0);
        host.Inventory.FailStockWith = new Error("db", "Mất kết nối.");
        await presenter.StartFreeReturnAsync(7);
        presenter.Scan("2*MI01");
        presenter.SetReason("Hàng bán chậm");

        await presenter.SubmitAsync();

        Assert.Null(host.SupplierReturns.Creates.Single().GoodsReceiptId);
        Assert.True(view.Closed);
    }

    [Fact]
    public void Cell_tones_follow_the_line()
    {
        var sheet = SupplierReturnSheet.FromReceipt(Receipt(milkStock: 0), [Milk, Yogurt]);
        var milk = sheet.LineOf(1);
        var yogurt = sheet.LineOf(2);
        sheet.SetQuantity(2, 2);
        sheet.SetUnitPrice(2, 4_000);

        Assert.Equal(Tone.Muted, SupplierReturnEditorPresenter.CellTone(milk, nameof(SupplierReturnSheetLine.Quantity)));
        Assert.False(SupplierReturnEditorPresenter.CanEditLine(milk));
        Assert.Equal(Tone.Info, SupplierReturnEditorPresenter.CellTone(yogurt, nameof(SupplierReturnSheetLine.Amount)));
        Assert.True(SupplierReturnEditorPresenter.IsCellBold(yogurt, nameof(SupplierReturnSheetLine.Quantity)));
        Assert.Equal(Tone.Warning, SupplierReturnEditorPresenter.CellTone(yogurt, nameof(SupplierReturnSheetLine.UnitPrice)));
        Assert.Equal(Tone.Normal, SupplierReturnEditorPresenter.CellTone(yogurt, nameof(SupplierReturnSheetLine.ProductName)));
        Assert.Equal("SC01 – Sữa chua", SupplierReturnEditorPresenter.LineTitle(yogurt));
        Assert.Contains($"Giá nhập thực tế {Vnd.Format(5_500)} (giá trả tối đa)", SupplierReturnEditorPresenter.LineInfo(yogurt));
    }

    private static readonly StockItem Beer = new(
        4, "BIA01", "BEERCAN", "Bia Tiger lon", 3, "Đồ uống", "lon", 72, 0, 10_500, 15_000, true,
        new StockPackList([new StockPack("lốc", 6, "PACK6"), new StockPack("thùng", 24, "CASE24")]));

    private static ReturnableReceiptDto BeerReceipt() => new(
        12,
        "PN261220-0001",
        new DateTimeOffset(2026, 12, 20, 3, 0, 0, TimeSpan.Zero),
        7,
        "Vinamilk",
        756_000,
        [new ReturnableReceiptLineDto(4, "BIA01", "Bia Tiger lon", "lon", 72, 0, 72, 10_500, "thùng", 24, 252_000)]);

    private static async Task<(TestHost Host, SupplierReturnEditorPresenter Presenter, FakeReturnEditorView View)> OpenBeerAsync()
    {
        var host = new TestHost(Permissions.PurchasesManage);
        host.Inventory.Stock.Add(Beer);
        host.Suppliers.Items.Add(Vinamilk(756_000));
        host.SupplierReturns.Returnable[BeerReceipt().Code] = BeerReceipt();
        var presenter = host.Get<SupplierReturnEditorPresenter>().For([Beer], [Vinamilk(756_000)]);
        var view = new FakeReturnEditorView();
        presenter.Attach(view);
        await presenter.StartAsync(receiptCode: BeerReceipt().Code);
        return (host, presenter, view);
    }

    [Fact]
    public async Task A_case_receipt_line_shows_case_limits_prices_and_the_units_to_switch_to()
    {
        var (host, presenter, view) = await OpenBeerAsync();
        using var _host = host;
        var line = presenter.Sheet!.Lines[0];

        Assert.Equal(
            "Trả được tối đa 3 thùng (72 lon) · tồn 72 lon\n"
            + $"Giá nhập thực tế {Vnd.Format(252_000)} / thùng (giá trả tối đa)\n"
            + $"Giá vốn hiện tại {Vnd.Format(10_500)} / lon\n"
            + "Trả theo: lon · lốc 6 · thùng 24 (Ctrl+U để đổi)",
            SupplierReturnEditorPresenter.LineInfo(line));
        Assert.Equal("Giá trả / thùng", SupplierReturnEditorPresenter.PriceCaption(line));
        Assert.Equal("Giá trả", SupplierReturnEditorPresenter.PriceCaption(null));
        Assert.True(SupplierReturnEditorPresenter.CanChangeUnit(line));
        Assert.False(SupplierReturnEditorPresenter.CanChangeUnit(null));
        Assert.Equal(Tone.Info, SupplierReturnEditorPresenter.CellTone(line, nameof(SupplierReturnSheetLine.UnitDisplay)));

        presenter.Scan("2*CASE24");
        Assert.Contains("SL 48", presenter.TotalsLine.Text);
        Assert.Contains("Ctrl+U", view.Messages[0].Text);
    }

    [Fact]
    public async Task Change_unit_cycles_the_selected_line_and_says_when_loose_cans_drop_out()
    {
        var (host, presenter, view) = await OpenBeerAsync();
        using var _host = host;
        var sheet = presenter.Sheet!;
        var line = sheet.Lines[0];
        view.SelectedLine = line;
        sheet.ChangeUnit(line.ProductId, null);
        sheet.SetQuantity(line.ProductId, 30);
        sheet.ChangeUnit(line.ProductId, "lốc");                // 5 lốc

        presenter.ChangeUnitSelected();                          // lốc → thùng: 1 thùng, 6 lon dropped

        Assert.Equal(("thùng", 1m), (line.Unit, line.Quantity));
        Assert.Equal(Tone.Warning, view.LastMessage.Tone);
        Assert.Contains("trả theo thùng (24 lon) – 1 thùng (= 24 lon)", view.LastMessage.Text);
        Assert.Contains("6 lon lẻ không còn trong phiếu", view.LastMessage.Text);
        Assert.Equal("qty", view.Focus[^1]);

        presenter.ChangeUnitSelected();                          // thùng → lon
        Assert.Equal(("lon", 24m), (line.Unit, line.Quantity));
        Assert.Equal(Tone.Muted, view.LastMessage.Tone);
    }

    [Fact]
    public async Task Change_unit_without_packs_or_a_selection_is_refused()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        presenter.ChangeUnitSelected();
        Assert.Equal((SupplierReturnEditorPresenter.NoSheetMessage, Tone.Danger), view.LastMessage);

        await presenter.StartAsync(receiptCode: "PN261201-0001");
        presenter.ChangeUnitSelected();
        Assert.Equal("Chọn một dòng để đổi đơn vị.", view.LastMessage.Text);

        view.SelectedLine = presenter.Sheet!.Lines[0];
        presenter.ChangeUnitSelected();
        Assert.Contains("chưa có đơn vị quy đổi", view.LastMessage.Text);
        Assert.Equal(1, view.Beeps);
    }
}
