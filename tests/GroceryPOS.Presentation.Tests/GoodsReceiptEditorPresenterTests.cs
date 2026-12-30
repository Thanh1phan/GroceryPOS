using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Partners;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Purchasing;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Purchasing;

namespace GroceryPOS.Presentation.Tests;

/// <summary>Phiếu nhập hàng editor.</summary>
public sealed class GoodsReceiptEditorPresenterTests
{
    private sealed class FakeEditorView : RecordingView, IGoodsReceiptEditorView
    {
        public GoodsReceiptDraftLine? SelectedLine { get; set; }
        public GoodsReceiptLineEdit? Typed { get; set; }
        public StockItem? Pick { get; set; }
        public List<(string Text, Tone Tone)> Messages { get; } = new();
        public List<(GoodsReceiptLineField Field, string Message)> LineErrors { get; } = new();
        public List<string> Focus { get; } = new();
        public List<bool> BusyStates { get; } = new();
        public int Beeps { get; private set; }
        public int TotalsRenders { get; private set; }
        public int LineRenders { get; private set; }
        public GoodsReceiptCompletion? Completion { get; private set; }
        public bool Closed { get; private set; }

        public (string Text, Tone Tone) LastMessage => Messages[^1];

        public void RenderHeader()
        {
        }

        public void RenderLines(GoodsReceiptDraftLine? select = null)
        {
            LineRenders++;
            SelectedLine = select ?? SelectedLine;
        }

        public void RenderTotals() => TotalsRenders++;

        public GoodsReceiptLineEdit ReadLineInput() => Typed!;

        public void ShowLineError(GoodsReceiptLineField field, string message) => LineErrors.Add((field, message));

        public void ShowMessage(string message, Tone tone) => Messages.Add((message, tone));

        public void Beep() => Beeps++;

        public void FocusScan(bool clear) => Focus.Add(clear ? "scan:clear" : "scan");

        public void FocusLineEditor() => Focus.Add("line");

        public void FocusNextLineField() => Focus.Add("next");

        public StockItem? PickProduct(IReadOnlyList<StockItem> catalog, string search) => Pick;

        public void SetBusy(bool busy) => BusyStates.Add(busy);

        public void ShowCompletion(GoodsReceiptCompletion completion, string supplierName) => Completion = completion;

        public void CloseEditor()
        {
            Closed = true;
            IsAlive = false;
        }
    }

    private static readonly SupplierDto Vinamilk = new(7, "NCC0007", "Vinamilk", null, "0901234567", null, null, null, 1_200_000, true);
    private static readonly SupplierDto Stopped = new(8, "NCC0008", "NCC cũ", null, null, null, null, null, 0, false);

    private static StockItem Item(int id, string code, string? barcode, decimal stock, decimal cost, decimal sell, bool active = true) =>
        new(id, code, barcode, $"SP {code}", 1, "Đồ uống", "lon", stock, 0, cost, sell, active);

    private static readonly StockItem Beer = Item(1, "BIA01", "8934588012112", stock: 10, cost: 11_000, sell: 14_000);
    private static readonly StockItem Water = Item(2, "NUOC01", "8934588063015", stock: 0, cost: 6_000, sell: 8_000);
    private static readonly StockItem Old = Item(3, "CU01", null, stock: 5, cost: 1_000, sell: 2_000, active: false);

    private static GoodsReceiptDto Saved(SaveGoodsReceiptRequest r, int id = 4, GoodsReceiptStatus status = GoodsReceiptStatus.Draft) => new(
        id, "PN261201-0001", status, status.DisplayName(), DateTimeOffset.UnixEpoch, r.SupplierId, "Vinamilk", r.SupplierInvoiceNo, r.Note,
        0, r.DiscountAmount, 0, r.PaidAmount, 0, status == GoodsReceiptStatus.Completed ? new DateTimeOffset(2026, 12, 1, 3, 15, 0, TimeSpan.Zero) : null,
        status == GoodsReceiptStatus.Cancelled ? "Nhập trùng" : null, []);

    private static GoodsReceiptCompletion Posted(GoodsReceiptDraft draft) =>
        new("PN261201-0001", draft.Total, draft.PaidAmount, draft.DebtAmount, 1_200_000 + draft.DebtAmount, []);

    private static (TestHost Host, GoodsReceiptEditorPresenter Presenter, FakeEditorView View) Open(
        GoodsReceiptDraft? draft = null, bool canChangePrices = true)
    {
        var host = new TestHost(Permissions.PurchasesManage);
        host.Inventory.Stock.AddRange([Beer, Water, Old]);
        host.Receipts.OnSave = r => Saved(r);
        var presenter = host.Get<GoodsReceiptEditorPresenter>()
            .For(draft ?? new GoodsReceiptDraft([Beer, Water, Old], canChangePrices), [Vinamilk, Stopped]);
        host.Receipts.OnComplete = _ => Posted(presenter.Draft);
        var view = new FakeEditorView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public async Task Offers_active_suppliers_and_describes_the_chosen_one()
    {
        var (host, presenter, view) = Open();
        using var _host = host;

        Assert.Equal(["NCC0007 – Vinamilk"], presenter.SupplierOptions.Select(o => o.Display));
        Assert.Equal("Phiếu nhập hàng mới", presenter.WindowTitle);
        Assert.StartsWith("Chọn nhà cung cấp", presenter.SupplierInfo);
        Assert.Equal(("Chưa chọn nhà cung cấp.", Tone.Muted), presenter.Status);
        Assert.False(presenter.CanSave);

        await presenter.SetSupplierAsync(7);
        Assert.Equal($"Vinamilk · 0901234567 · công nợ hiện tại {Vnd.Format(1_200_000)}", presenter.SupplierInfo);
        Assert.True(view.TotalsRenders > 0);   // draft changes redraw the totals
        Assert.Equal("Giá bán mới (để trống = giữ nguyên)", presenter.NewPriceCaption);
    }

    [Fact]
    public void Keeps_an_inactive_supplier_that_the_draft_already_uses()
    {
        var draft = new GoodsReceiptDraft([Beer], canChangePrices: false);
        draft.SetSupplier(8);
        var (host, presenter, _) = Open(draft);
        using var _host = host;

        Assert.Equal(2, presenter.SupplierOptions.Count);
        Assert.EndsWith("ĐÃ NGỪNG GIAO DỊCH", presenter.SupplierInfo);
        Assert.Equal("Giá bán mới (cần quyền đổi giá)", presenter.NewPriceCaption);
    }

    [Fact]
    public void Scans_add_lines_and_unknown_codes_beep()
    {
        var (host, presenter, view) = Open();
        using var _host = host;

        presenter.Scan("24*8934588012112");
        Assert.Equal(24m, presenter.Draft.Find(1)!.Quantity);
        Assert.Same(presenter.Draft.Find(1), view.SelectedLine);
        Assert.Equal(Tone.Muted, view.LastMessage.Tone);
        Assert.Equal("scan:clear", view.Focus[^1]);

        presenter.Scan("CU01");
        Assert.Equal(1, view.Beeps);
        Assert.Equal(Tone.Danger, view.LastMessage.Tone);
        Assert.Contains("ngừng kinh doanh", view.LastMessage.Text);

        presenter.Scan("  ");
        Assert.Equal(2, view.Focus.Count);   // empty scan does nothing
    }

    [Fact]
    public void Picked_product_is_added_and_its_quantity_focused()
    {
        var (host, presenter, view) = Open();
        using var _host = host;

        view.Pick = Water;
        presenter.PickProduct("nuoc");
        Assert.Equal("Đã thêm SP NUOC01. Nhập số lượng và giá nhập.", view.LastMessage.Text);
        Assert.Equal("line", view.Focus[^1]);

        presenter.PickProduct("nuoc");
        Assert.Equal(2m, presenter.Draft.Find(2)!.Quantity);
        Assert.Equal("SP NUOC01: tăng thêm 1 lon.", view.LastMessage.Text);

        view.Pick = null;
        var before = view.Messages.Count;
        presenter.PickProduct(null);
        Assert.Equal(before, view.Messages.Count);
    }

    [Fact]
    public async Task Suggestions_fill_missing_low_stock_products()
    {
        var (host, presenter, view) = Open();
        using var _host = host;

        await presenter.AddSuggestionsAsync();
        Assert.Equal("Không có sản phẩm nào dưới định mức tồn kho.", view.LastMessage.Text);

        host.Receipts.Suggestions.Add(new ReorderSuggestion(2, "NUOC01", "SP NUOC01", "lon", 0, 12, 24, 6_000));
        await presenter.AddSuggestionsAsync();
        Assert.StartsWith("Đã thêm 1 sản phẩm sắp hết", view.LastMessage.Text);
        await presenter.AddSuggestionsAsync();
        Assert.Equal("Các sản phẩm sắp hết đã có trong phiếu.", view.LastMessage.Text);

        host.Receipts.FailSuggestWith = new Error("x", "Lỗi kết nối");
        await presenter.AddSuggestionsAsync();
        Assert.Equal(("Lỗi kết nối", Tone.Danger), view.LastMessage);
    }

    [Fact]
    public void Line_editor_errors_land_on_their_box_and_change_nothing()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        presenter.Scan("BIA01");

        view.Typed = new GoodsReceiptLineEdit(0, 12_000, 0, null);
        Assert.False(presenter.ApplyLine(backToScan: false));
        Assert.Equal(GoodsReceiptLineField.Quantity, view.LineErrors[^1].Field);

        view.Typed = new GoodsReceiptLineEdit(2, 10_000, 30_000, null);
        Assert.False(presenter.ApplyLine(backToScan: false));
        Assert.Equal(GoodsReceiptLineField.Discount, view.LineErrors[^1].Field);
        Assert.Equal(1m, presenter.Draft.Find(1)!.Quantity);

        view.Typed = new GoodsReceiptLineEdit(12, 10_000, 0, 15_000);
        Assert.True(presenter.ApplyLine(backToScan: false));
        Assert.Equal("next", view.Focus[^1]);
        Assert.Equal(15_000m, presenter.Draft.Find(1)!.NewSellPrice);
        Assert.True(presenter.ApplyLine(backToScan: true));
        Assert.Equal("scan", view.Focus[^1]);

        Assert.Equal(GoodsReceiptLineField.NewSellPrice, GoodsReceiptEditorPresenter.FieldFor("Giá bán mới của \"x\" không được âm."));
        Assert.Equal(GoodsReceiptLineField.UnitCost, GoodsReceiptEditorPresenter.FieldFor("Giá nhập của \"x\" không được âm."));
    }

    [Fact]
    public void Lot_and_expiry_are_applied_with_the_line_and_a_bad_one_changes_nothing()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        presenter.Scan("BIA01");
        Assert.Equal(new DateOnly(2026, 11, 20), presenter.Today);

        // A date that is not a date: shown on the expiry box, quantity not applied either.
        view.Typed = new GoodsReceiptLineEdit(5, 11_000, 0, null, "A1", "31/02/2027");
        Assert.False(presenter.ApplyLine(backToScan: true));
        Assert.Equal((GoodsReceiptLineField.ExpiryDate, ExpiryDateText.Hint), view.LineErrors[^1]);
        Assert.Equal(1m, presenter.Draft.Find(1)!.Quantity);

        // Expired goods are refused the same way; a too-long lot number lands on the lot box.
        view.Typed = new GoodsReceiptLineEdit(5, 11_000, 0, null, "A1", "19/11/2026");
        Assert.False(presenter.ApplyLine(backToScan: true));
        Assert.Equal(GoodsReceiptLineField.ExpiryDate, view.LineErrors[^1].Field);
        Assert.Contains("hết hạn", view.LineErrors[^1].Message, StringComparison.Ordinal);
        view.Typed = new GoodsReceiptLineEdit(5, 11_000, 0, null, new string('X', 33), "12/2027");
        Assert.False(presenter.ApplyLine(backToScan: true));
        Assert.Equal(GoodsReceiptLineField.LotNumber, view.LineErrors[^1].Field);
        Assert.Equal(1m, presenter.Draft.Find(1)!.Quantity);

        // Month/year only means the end of that month.
        view.Typed = new GoodsReceiptLineEdit(5, 11_000, 0, null, "a1", "12/2027");
        Assert.True(presenter.ApplyLine(backToScan: true));
        var line = presenter.Draft.Find(1)!;
        Assert.Equal((5m, "A1", (DateOnly?)new DateOnly(2027, 12, 31)), (line.Quantity, line.LotNumber, line.ExpiryDate));
        Assert.Equal("A1 · 31/12/2027", line.LotDisplay);
    }

    [Fact]
    public void Preview_and_cells_flag_below_cost_and_cost_jumps()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        presenter.Scan("BIA01");
        var line = presenter.Draft.Find(1)!;

        Assert.Equal(Tone.Muted, GoodsReceiptEditorPresenter.LinePreview(line).Tone);
        Assert.Equal(Tone.Normal, GoodsReceiptEditorPresenter.CellTone(line, nameof(GoodsReceiptDraftLine.NewAverageCost)));

        presenter.Draft.UpdateLine(1, 10, 14_000);       // +27 % cost
        Assert.Equal(Tone.Warning, GoodsReceiptEditorPresenter.LinePreview(line).Tone);
        Assert.Equal(Tone.Warning, GoodsReceiptEditorPresenter.CellTone(line, nameof(GoodsReceiptDraftLine.StatusName)));
        Assert.Equal(Tone.Normal, GoodsReceiptEditorPresenter.CellTone(line, nameof(GoodsReceiptDraftLine.MarginPercent)));

        presenter.Draft.UpdateLine(1, 100, 20_000);      // sells below the new cost
        Assert.Equal(Tone.Danger, GoodsReceiptEditorPresenter.LinePreview(line).Tone);
        Assert.Equal(Tone.Danger, GoodsReceiptEditorPresenter.CellTone(line, nameof(GoodsReceiptDraftLine.MarginPercent)));

        presenter.Draft.UpdateLine(1, 100, 20_000, newSellPrice: 26_000);
        Assert.Equal(Tone.Info, GoodsReceiptEditorPresenter.CellTone(line, nameof(GoodsReceiptDraftLine.SellPriceAfter)));
        Assert.Contains("Giá bán 26.000", GoodsReceiptEditorPresenter.LinePreview(line).Text);
        Assert.Equal(string.Empty, GoodsReceiptEditorPresenter.LinePreview(null).Text);
    }

    [Fact]
    public async Task Totals_debt_and_status_follow_the_draft()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("10*BIA01");

        Assert.Equal($"1 SP · SL 10 · tiền hàng {Vnd.Format(110_000)}", presenter.AmountsText);
        Assert.Equal($"Tổng {Vnd.Format(110_000)}", presenter.TotalText);
        Assert.Equal(($"Ghi nợ NCC: {Vnd.Format(110_000)}", Tone.Warning), presenter.DebtLine);
        Assert.Equal(("Có thay đổi chưa lưu.", Tone.Muted), presenter.Status);
        Assert.True(presenter.ShouldAskToSaveOnClose);

        presenter.SetPayInFull(true);
        Assert.Equal(Tone.Muted, presenter.DebtLine.Tone);
        presenter.SetPaidAmount(200_000);
        Assert.Equal(Tone.Danger, presenter.Status.Tone);
        Assert.False(presenter.CanSave);
    }

    [Fact]
    public async Task Saves_the_draft_and_takes_its_code()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("BIA01");
        presenter.SetReference(" HD-01 ", null);

        Assert.True(await presenter.SaveAsync());
        Assert.Equal("HD-01", host.Receipts.Saves.Single().SupplierInvoiceNo);
        Assert.True(presenter.Saved);
        Assert.Equal("Phiếu nhập PN261201-0001 · Phiếu tạm", presenter.Heading);
        Assert.StartsWith("Đã lưu phiếu tạm PN261201-0001", view.LastMessage.Text);
        Assert.Equal([true, false], view.BusyStates);
        Assert.False(presenter.ShouldAskToSaveOnClose);
        Assert.Equal(("Sẵn sàng hoàn thành nhập kho.", Tone.Success), presenter.Status);

        host.Receipts.OnSave = _ => new Error("receipt.supplier", "Nhà cung cấp \"Vinamilk\" đã ngừng giao dịch.");
        presenter.Scan("BIA01");
        Assert.False(await presenter.SaveAsync());
        Assert.Equal(Tone.Danger, view.LastMessage.Tone);
        Assert.False(view.Closed);
    }

    [Fact]
    public async Task Save_and_close_closes_only_when_saved()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("BIA01");

        host.Receipts.OnSave = _ => new Error("x", "Lỗi");
        await presenter.SaveAndCloseAsync();
        Assert.False(view.Closed);

        host.Receipts.OnSave = r => Saved(r);
        await presenter.SaveAndCloseAsync();
        Assert.True(view.Closed);
    }

    [Fact]
    public async Task Completes_after_confirmation_shows_the_summary_and_closes()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("10*BIA01");

        view.ConfirmAnswer = false;
        await presenter.CompleteAsync();
        Assert.Empty(host.Receipts.Saves);
        Assert.StartsWith("Hoàn thành phiếu nhập từ Vinamilk?", view.Questions.Single());
        Assert.DoesNotContain("Đã cập nhật tồn kho", view.Questions.Single());

        view.ConfirmAnswer = true;
        await presenter.CompleteAsync();
        Assert.Equal(["prices:7", "save:", "complete:4"], host.Receipts.Calls);
        Assert.NotNull(view.Completion);
        Assert.True(view.Closed);
        Assert.True(presenter.Saved);
    }

    [Fact]
    public async Task Complete_is_blocked_until_the_receipt_can_be_saved()
    {
        var (host, presenter, view) = Open();
        using var _host = host;

        await presenter.CompleteAsync();
        Assert.Equal(("Chưa chọn nhà cung cấp.", Tone.Danger), view.LastMessage);
        Assert.Empty(view.Questions);
        Assert.Empty(host.Inventory.Calls);
    }

    [Fact]
    public async Task Changed_cost_or_price_stops_F9_for_review_with_the_new_preview()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("10*BIA01");
        var line = presenter.Draft.Find(1)!;
        Assert.False(line.IsBelowCost);

        // Another counter completed a receipt at a much higher cost while this one was being typed in.
        host.Inventory.Stock[0] = Beer with { StockQuantity = 100, CostPrice = 15_000 };
        await presenter.CompleteAsync();

        Assert.Empty(view.Questions);
        Assert.Empty(host.Receipts.Saves);
        Assert.Equal(Tone.Warning, view.LastMessage.Tone);
        Assert.StartsWith("Giá vốn / giá bán của 1 sản phẩm đã thay đổi từ khi mở phiếu (SP BIA01)", view.LastMessage.Text);
        Assert.Equal(15_000m, line.CurrentCost);
        Assert.True(line.IsBelowCost);              // 14.000 ₫ shelf price is now below the new average cost
        Assert.Equal(11_000m, line.UnitCost);       // what the user typed is kept

        // Reviewed: F9 again goes on and warns about the below-cost line.
        await presenter.CompleteAsync();
        Assert.Contains("⚠ 1 sản phẩm sẽ có giá bán ≤ giá vốn mới.", view.Questions.Single());
        Assert.True(view.Closed);
    }

    [Fact]
    public async Task Stock_only_changes_refresh_the_preview_and_are_mentioned()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("10*BIA01");
        host.Inventory.Stock[0] = Beer with { StockQuantity = 4 };
        view.ConfirmAnswer = false;

        await presenter.CompleteAsync();

        Assert.Contains("Đã cập nhật tồn kho mới nhất của 1 sản phẩm", view.Questions.Single());
        Assert.Equal(4m, presenter.Draft.Find(1)!.StockBefore);
        Assert.True(presenter.Draft.IsDirty);       // still unsaved, but the refresh itself is not a change
    }

    [Fact]
    public async Task Product_stopped_meanwhile_blocks_completion()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("BIA01");
        host.Inventory.Stock[0] = Beer with { IsActive = false };

        await presenter.CompleteAsync();

        Assert.Equal(("SP BIA01 vừa ngừng kinh doanh – hãy bỏ dòng này rồi hoàn thành lại.", Tone.Danger), view.LastMessage);
        Assert.Contains("ngừng kinh doanh", presenter.Draft.Blocker);
        Assert.False(presenter.CanSave);
    }

    [Fact]
    public async Task Unreadable_products_do_not_stop_completion()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("BIA01");
        host.Inventory.FailStockWith = new Error("x", "Lỗi");

        await presenter.CompleteAsync();

        Assert.Single(view.Questions);
        Assert.True(view.Closed);
    }

    [Fact]
    public async Task Draft_completed_on_another_machine_is_reported_and_the_editor_closes()
    {
        var draft = new GoodsReceiptDraft([Beer, Water], canChangePrices: true);
        draft.SetSupplier(7);
        draft.Add(1);
        draft.MarkSaved(Saved(draft.BuildRequest().Value));
        var (host, presenter, view) = Open(draft);
        using var _host = host;
        presenter.Scan("BIA01");
        host.Receipts.Details[4] = Saved(draft.BuildRequest().Value, status: GoodsReceiptStatus.Completed);
        host.Receipts.OnSave = _ => new Error("receipt.status", "Phiếu nhập PN261201-0001 đã hoàn thành, không thể thay đổi.");

        Assert.False(await presenter.SaveAsync());

        Assert.StartsWith("Phiếu nhập PN261201-0001 đã được hoàn thành nhập kho ở máy khác lúc 10:15 01/12.", view.Infos.Single());
        Assert.True(view.Closed);
        Assert.True(presenter.Saved);               // the list behind must reload
        Assert.True(presenter.ClosedElsewhere);
        Assert.False(presenter.ShouldAskToSaveOnClose);
        Assert.False(presenter.CanSave);
        Assert.DoesNotContain(view.Messages, m => m.Tone == Tone.Danger);
    }

    [Fact]
    public async Task Draft_cancelled_on_another_machine_names_the_reason()
    {
        var draft = new GoodsReceiptDraft([Beer], canChangePrices: true);
        draft.SetSupplier(7);
        draft.Add(1);
        draft.MarkSaved(Saved(draft.BuildRequest().Value));
        var (host, presenter, view) = Open(draft);
        using var _host = host;
        host.Receipts.Details[4] = Saved(draft.BuildRequest().Value, status: GoodsReceiptStatus.Cancelled);
        host.Receipts.OnComplete = _ => new Error("receipt.status", "Phiếu nhập PN261201-0001 đã hủy, không thể thay đổi.");

        await presenter.CompleteAsync();

        Assert.Equal("Phiếu nhập PN261201-0001 đã bị hủy ở máy khác (lý do: Nhập trùng). Các thay đổi trên màn hình này không được lưu.", view.Infos.Single());
        Assert.True(view.Closed);
        Assert.Null(view.Completion);
    }

    [Fact]
    public async Task Other_status_errors_on_a_draft_that_is_still_a_draft_are_shown_as_is()
    {
        var draft = new GoodsReceiptDraft([Beer], canChangePrices: true);
        draft.SetSupplier(7);
        draft.Add(1);
        draft.MarkSaved(Saved(draft.BuildRequest().Value));
        var (host, presenter, view) = Open(draft);
        using var _host = host;
        host.Receipts.Details[4] = Saved(draft.BuildRequest().Value);
        presenter.Scan("BIA01");
        host.Receipts.OnSave = _ => PurchasingErrors.ReceiptNotFound;
        host.Receipts.Details.Remove(4);

        Assert.False(await presenter.SaveAsync());
        Assert.StartsWith("Phiếu nhập PN261201-0001 không còn tồn tại", view.Infos.Single());

        var (host2, presenter2, view2) = Open();
        using var _host2 = host2;
        await presenter2.SetSupplierAsync(7);
        presenter2.Scan("BIA01");
        host2.Receipts.OnSave = _ => PurchasingErrors.ReceiptNotFound;
        Assert.False(await presenter2.SaveAsync());   // never saved: nothing to look up
        Assert.Equal((PurchasingErrors.ReceiptNotFound.Message, Tone.Danger), view2.LastMessage);
        Assert.False(view2.Closed);
    }

    private static readonly StockItem CaseBeer = new(
        5, "BIA24", "CAN24", "Bia Tiger", 1, "Đồ uống", "lon", 24, 0, 10_000, 15_000, true,
        new StockPackList([new("thùng", 24, "CASE24")]));

    [Fact]
    public async Task Ctrl_U_receives_the_line_by_the_case_and_back()
    {
        var draft = new GoodsReceiptDraft([CaseBeer, Water], canChangePrices: true);
        var (host, presenter, view) = Open(draft);
        using var _host = host;
        await presenter.SetSupplierAsync(7);
        presenter.Scan("CAN24");
        Assert.Contains("Có thể nhập theo thùng (24) – Ctrl+U", GoodsReceiptEditorPresenter.LineInfo(view.SelectedLine));
        Assert.Equal("Giá nhập / lon (chưa CK)", GoodsReceiptEditorPresenter.CostCaption(view.SelectedLine));

        presenter.ChangeUnit();

        var line = view.SelectedLine!;
        Assert.Equal("thùng", line.Unit);
        Assert.Equal(240_000m, line.UnitCost);
        Assert.Equal(Tone.Muted, view.LastMessage.Tone);
        Assert.Contains("nhập theo thùng (24 lon) · SL 1 thùng", view.LastMessage.Text.Replace('\u00A0', ' '));
        Assert.Equal("line", view.Focus[^1]);
        Assert.Equal("Giá nhập / thùng (chưa CK)", GoodsReceiptEditorPresenter.CostCaption(line));
        Assert.EndsWith("– giá 1 lon", presenter.NewPriceCaptionFor(line));
        Assert.Contains("Nhập theo thùng (24 lon)", GoodsReceiptEditorPresenter.LineInfo(line));
        var preview = GoodsReceiptEditorPresenter.LinePreview(line).Text.Replace('\u00A0', ' ');
        Assert.Contains("240.000 ₫ / thùng = 10.000 ₫ / lon", preview);
        Assert.Contains("tồn sau 48 lon (+24)", preview);

        presenter.ChangeUnit();
        Assert.False(view.SelectedLine!.IsPack);
    }

    [Fact]
    public void Ctrl_U_on_a_product_without_packs_says_where_to_add_them()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        presenter.ChangeUnit();
        Assert.StartsWith("Chọn một dòng", view.LastMessage.Text);

        presenter.Scan("BIA01");
        presenter.ChangeUnit();

        Assert.Contains("chưa có đơn vị quy đổi", view.LastMessage.Text);
        Assert.False(GoodsReceiptEditorPresenter.CanChangeUnit(view.SelectedLine));
    }

    [Fact]
    public void Scanning_a_can_onto_a_case_line_beeps_and_selects_the_line()
    {
        var draft = new GoodsReceiptDraft([CaseBeer], canChangePrices: true);
        var (host, presenter, view) = Open(draft);
        using var _host = host;
        presenter.Scan("CASE24");
        var beeps = view.Beeps;

        presenter.Scan("CAN24");

        Assert.Equal(beeps + 1, view.Beeps);
        Assert.Equal(Tone.Warning, view.LastMessage.Tone);
        Assert.Equal(1m, view.SelectedLine!.Quantity);
    }

    [Fact]
    public void Review_message_names_lines_whose_pack_changed()
    {
        var draft = new GoodsReceiptDraft([CaseBeer], canChangePrices: true);
        draft.Add(5, 1, "thùng");
        var refresh = draft.RefreshCatalog([CaseBeer with { Packs = new StockPackList([new("thùng", 20, "CASE24")]) }]);

        Assert.StartsWith("Quy cách đóng gói của Bia Tiger vừa thay đổi", GoodsReceiptEditorPresenter.ReviewMessage(refresh));
    }

    private static SupplierPrice LastPrice(int productId, string unit, int factor, decimal cost) =>
        new(productId, unit, factor, cost, "PN261210-0003", new DateTimeOffset(2026, 12, 10, 3, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Choosing_the_supplier_fills_its_last_prices_and_says_so()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        host.Receipts.Prices[7] = [LastPrice(1, "lon", 1, 10_500)];
        presenter.Scan("24*BIA01");
        presenter.Scan("NUOC01");

        await presenter.SetSupplierAsync(7);

        var beer = presenter.Draft.Find(1)!;
        Assert.Equal(10_500m, beer.UnitCost);
        Assert.Equal(6_000m, presenter.Draft.Find(2)!.UnitCost);
        Assert.Equal(("Đã điền giá nhập lần trước của Vinamilk cho 1 dòng – đối chiếu lại với hóa đơn của NCC.", Tone.Muted), view.LastMessage);
        Assert.Contains("NCC lần trước: 10.500 ₫ / lon (PN261210-0003)", GoodsReceiptEditorPresenter.LineInfo(beer));
        Assert.Equal(Tone.Normal, GoodsReceiptEditorPresenter.CellTone(beer, nameof(GoodsReceiptDraftLine.UnitCost)));

        presenter.Draft.UpdateLine(1, 24, 11_000);
        Assert.Equal("NCC lần trước: 10.500 ₫ / lon (PN261210-0003) · giá này +4,8%", GoodsReceiptEditorPresenter.LastPurchaseText(beer));
        Assert.Equal(Tone.Warning, GoodsReceiptEditorPresenter.CellTone(beer, nameof(GoodsReceiptDraftLine.UnitCost)));
        Assert.Null(GoodsReceiptEditorPresenter.LastPurchaseText(presenter.Draft.Find(2)));
    }

    [Fact]
    public async Task Prices_are_loaded_when_a_draft_opens_with_its_supplier()
    {
        var draft = new GoodsReceiptDraft([Beer, Water, Old], canChangePrices: true);
        draft.SetSupplier(7);
        var (host, presenter, view) = Open(draft);
        using var _host = host;
        host.Receipts.Prices[7] = [LastPrice(2, "lon", 1, 5_800)];

        await presenter.LoadSupplierPricesAsync();
        presenter.Scan("NUOC01");

        Assert.Equal(5_800m, presenter.Draft.Find(2)!.UnitCost);
        Assert.Contains("prices:7", host.Receipts.Calls);
    }

    [Fact]
    public async Task Unreadable_prices_keep_the_cost_and_warn()
    {
        var (host, presenter, view) = Open();
        using var _host = host;
        host.Receipts.FailPricesWith = new Error("forbidden", "Bạn không có quyền nhập hàng.");
        presenter.Scan("BIA01");

        await presenter.SetSupplierAsync(7);

        Assert.Equal(11_000m, presenter.Draft.Find(1)!.UnitCost);
        Assert.Equal(("Không tải được giá nhập lần trước của NCC: Bạn không có quyền nhập hàng.", Tone.Warning), view.LastMessage);
    }
}
