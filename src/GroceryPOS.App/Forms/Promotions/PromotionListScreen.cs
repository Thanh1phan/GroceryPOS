using GroceryPOS.Domain.Promotions;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Promotions;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Forms.Core;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.App.Forms.Promotions;

/// <summary>
/// Khuyến mãi: every promotion with its live status (đang chạy / ngoài khung giờ / sắp diễn ra / đã hết / đã dừng),
/// filtered by status. Tạo khuyến mãi (F2) asks the type first, Enter opens (Sửa or Xem), Sao chép starts a new
/// promotion from an old one, Dừng / Hủy stops it early. Passive MVP view of <see cref="PromotionListPresenter"/>.
/// </summary>
internal sealed class PromotionListScreen : BaseListView<PromotionRow>, IPromotionListView
{
    private readonly IServiceProvider _services;
    private readonly PromotionListPresenter _presenter;
    private readonly Label _counts;

    public PromotionListScreen(IServiceProvider services)
    {
        _services = services;
        _presenter = services.GetRequiredService<PromotionListPresenter>();
        _presenter.Attach(this);
        var canManage = _presenter.CanManage;

        Grid.EmptyText = "Không có chương trình khuyến mãi nào.";
        Grid.SearchPlaceholder = "Tìm mã, tên, sản phẩm…";
        Grid.AddTextColumn(nameof(PromotionRow.Code), "Mã", width: 80);
        Grid.AddTextColumn(nameof(PromotionRow.Name), "Tên chương trình", width: 200);
        Grid.AddTextColumn(nameof(PromotionRow.TypeName), "Loại", width: 120);
        Grid.AddTextColumn(nameof(PromotionRow.Summary), "Nội dung");
        Grid.AddTextColumn(nameof(PromotionRow.ScheduleText), "Thời gian", width: 230);
        Grid.AddTextColumn(nameof(PromotionRow.StatusText), "Trạng thái", width: 190);
        Grid.InnerGrid.CellFormatting += OnCellFormatting;

        var filter = new ModernComboBox
        {
            Width = 170,
            DropDownStyle = ComboBoxStyle.DropDownList,
            ReserveMessageSpace = false,
            DisplayMember = nameof(PromotionFilterOption.Name),
            ValueMember = nameof(PromotionFilterOption.Filter),
            DataSource = PromotionFilterOption.All.ToList(),
        };
        filter.SelectedIndexChanged += async (_, _) =>
        {
            if (filter.SelectedValue is PromotionFilter value && value != _presenter.Filter)
            {
                _presenter.Filter = value;
                await RefreshDataAsync();
            }
        };
        _counts = new Label { AutoSize = true, Margin = new Padding(12, 12, 0, 0) };
        Grid.ToolbarItems.Controls.AddRange([filter, _counts]);

        AddCommand(new ListCommand<PromotionRow>("Tạo khuyến mãi (F2)") { Allowed = canManage }, _presenter.AddAsync, ButtonVariant.Primary, Glyphs.Add);
        AddCommand(
            new ListCommand<PromotionRow>("Sửa") { TextFor = _presenter.OpenText, LongestText = "Sửa" },
            _presenter.OpenAsync,
            iconGlyph: Glyphs.Edit,
            isDefault: true);
        AddCommand(new ListCommand<PromotionRow>("Sao chép") { Allowed = canManage }, _presenter.CopyAsync, iconGlyph: Glyphs.Copy);
        AddCommand(
            new ListCommand<PromotionRow>("Dừng khuyến mãi")
            {
                Allowed = canManage,
                EnabledWhen = row => row.CanStop,
                TextFor = PromotionListPresenter.StopText,
                LongestText = "Hủy chương trình",
            },
            _presenter.StopAsync,
            ButtonVariant.Danger,
            Glyphs.Cancel);
    }

    bool IView.IsAlive => IsAlive;

    protected override object? KeyOf(PromotionRow item) => item.Id;

    protected override Task<IReadOnlyList<PromotionRow>?> LoadItemsAsync(CancellationToken cancellationToken) =>
        _presenter.LoadAsync(cancellationToken);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F2 && _presenter.CanManage)
        {
            _ = RunAddAsync();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    PromotionType? IPromotionListView.ChooseType()
    {
        using var dialog = new PromotionTypeDialog();
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedType : null;
    }

    bool IPromotionListView.OpenEditor(PromotionEditorRequest request)
    {
        using var dialog = new PromotionEditForm(_services.GetRequiredService<PromotionEditPresenter>().For(request));
        return dialog.ShowDialog(this) == DialogResult.OK;
    }

    Task IPromotionListView.ReloadAsync() => RefreshDataAsync();

    void IPromotionListView.ShowCounts(string text) => _counts.Text = text;

    private async Task RunAddAsync()
    {
        try
        {
            await _presenter.AddAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ToastError(ex.Message, PromotionListPresenter.Title);
        }
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || Grid.InnerGrid.Rows[e.RowIndex].Tag is not PromotionRow row || e.CellStyle is not { } style)
        {
            return;
        }

        var tone = Grid.Columns[e.ColumnIndex].DataPropertyName == nameof(PromotionRow.StatusText)
            ? row.StatusTone
            : row.Status is PromotionStatus.Ended or PromotionStatus.Stopped ? Tone.Muted : Tone.Normal;
        if (tone != Tone.Normal)
        {
            style.ForeColor = tone.ToColor(ThemeManager.Current.Colors, style.ForeColor);
        }
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
