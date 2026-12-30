using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Domain.Purchasing;

namespace GroceryPOS.Application.Tests;

public class ExpiryDateTextTests
{
    [Theory]
    [InlineData("15/01/2027", 2027, 1, 15)]
    [InlineData(" 5/1/27 ", 2027, 1, 5)]
    [InlineData("15-01-2027", 2027, 1, 15)]
    [InlineData("15.01.2027", 2027, 1, 15)]
    [InlineData("150127", 2027, 1, 15)]
    [InlineData("15012027", 2027, 1, 15)]
    [InlineData("03/2027", 2027, 3, 31)] // month/year only = last day of the month
    [InlineData("2/28", 2028, 2, 29)] // leap year
    [InlineData("29/02/2028", 2028, 2, 29)]
    public void Reads_the_dates_printed_on_packs(string text, int year, int month, int day)
    {
        Assert.True(ExpiryDateText.TryParse(text, out var date));
        Assert.Equal(new DateOnly(year, month, day), date);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_means_no_expiry_date(string? text)
    {
        Assert.True(ExpiryDateText.TryParse(text, out var date));
        Assert.Null(date);
    }

    [Theory]
    [InlineData("31/02/2027")]
    [InlineData("29/02/2027")]
    [InlineData("15/13/2027")]
    [InlineData("0/1/2027")]
    [InlineData("15/01/027")]
    [InlineData("15/01")]
    [InlineData("1501")]
    [InlineData("1/1/1/2027")]
    [InlineData("HSD 15/01/2027")]
    [InlineData("15/01/20271")]
    public void Refuses_what_is_not_a_real_date(string text)
    {
        Assert.False(ExpiryDateText.TryParse(text, out var date));
        Assert.Null(date);
    }

    [Fact]
    public void Formats_for_the_editor()
    {
        Assert.Equal("05/01/2027", ExpiryDateText.Format(new DateOnly(2027, 1, 5)));
        Assert.Equal(string.Empty, ExpiryDateText.Format(null));
    }
}

public class GoodsReceiptDraftLotTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);

    private static GoodsReceiptDraft NewDraft()
    {
        var draft = new GoodsReceiptDraft(
            [new StockItem(1, "SUA01", null, "Sữa tươi", 1, "Sữa", "hộp", 5, 0, 7_000, 9_000, true)], canChangePrices: true);
        draft.SetSupplier(7);
        Assert.True(draft.Add(1, 10).IsSuccess);
        return draft;
    }

    [Fact]
    public void Lot_and_expiry_are_kept_on_the_line_and_sent_with_the_request()
    {
        var draft = NewDraft();
        Assert.True(draft.SetLot(1, " l-01 ", Today.AddDays(90), Today).IsSuccess);

        var line = draft.Lines.Single();
        Assert.Equal(("L-01", (DateOnly?)Today.AddDays(90), "L-01 · 30/03/2027"), (line.LotNumber, line.ExpiryDate, line.LotDisplay));
        var input = draft.BuildRequest().Value.Lines.Single();
        Assert.Equal(("L-01", (DateOnly?)Today.AddDays(90)), (input.LotNumber, input.ExpiryDate));

        // Clearing both leaves the line without a lot.
        Assert.True(draft.SetLot(1, "  ", null, Today).IsSuccess);
        Assert.Equal((null, null, string.Empty), (line.LotNumber, line.ExpiryDate, line.LotDisplay));
    }

    [Fact]
    public void Expired_goods_and_long_lot_numbers_are_refused_without_changing_the_line()
    {
        var draft = NewDraft();
        draft.SetLot(1, "A", Today, Today); // expiring today is fine

        var expired = draft.SetLot(1, "B", Today.AddDays(-1), Today);
        Assert.Equal("\"Sữa tươi\" đã hết hạn sử dụng (29/12/2026) – không nhập hàng hết hạn.", expired.Error.Message);
        Assert.True(draft.SetLot(1, new string('X', StockLot.LotNumberLength + 1), null, Today).IsFailure);
        Assert.True(draft.SetLot(1, null, new DateOnly(2205, 1, 1), Today).IsFailure);
        Assert.True(draft.SetLot(99, "A", null, Today).IsFailure);
        Assert.Equal(("A", (DateOnly?)Today), (draft.Lines[0].LotNumber, draft.Lines[0].ExpiryDate));
    }

    [Fact]
    public void Setting_the_same_lot_again_does_not_mark_the_draft_changed()
    {
        var draft = NewDraft();
        draft.SetLot(1, "A", Today, Today);
        var changes = 0;
        draft.Changed += (_, _) => changes++;

        draft.SetLot(1, "a", Today, Today);
        Assert.Equal(0, changes);
        draft.SetLot(1, "a", Today.AddDays(1), Today);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_saved_draft_reopens_with_its_lots()
    {
        var dto = new GoodsReceiptDto(
            5, "PN261230-0001", GoodsReceiptStatus.Draft, "Phiếu tạm", DateTimeOffset.UnixEpoch, 7, "NCC", null, null,
            70_000, 0, 70_000, 0, 70_000, null, null,
            [new GoodsReceiptLineDto(1, "SUA01", "Sữa tươi", "hộp", 10, 7_000, 0, 0, 70_000, 7_000, null, LotNumber: "L1", ExpiryDate: Today)]);
        var draft = GoodsReceiptDraft.FromDto(
            [new StockItem(1, "SUA01", null, "Sữa tươi", 1, "Sữa", "hộp", 5, 0, 7_000, 9_000, true)], true, dto);

        Assert.Equal(("L1", (DateOnly?)Today), (draft.Lines[0].LotNumber, draft.Lines[0].ExpiryDate));
        Assert.Equal("L1", draft.BuildRequest().Value.Lines[0].LotNumber);
    }
}

public class StockAdjustmentOnNegativeStockTests
{
    [Fact]
    public void Stock_found_while_the_product_is_oversold_can_be_added()
    {
        var oversold = new StockItem(1, "BIA01", null, "Bia", 1, "Đồ uống", "lon", -5, 0, 11_000, 14_000, true);
        var draft = new StockAdjustmentDraft(oversold);
        draft.SetReason(StockAdjustmentReason.Found);
        draft.SetQuantity(2);
        Assert.Null(draft.Blocker); // stock goes −5 → −3: an increase is never blocked

        draft.SetReason(StockAdjustmentReason.Damaged);
        Assert.NotNull(draft.Blocker); // a decrease still is
    }
}
