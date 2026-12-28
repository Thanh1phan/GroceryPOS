# GroceryPOS – Roadmap

Checklist of milestones. Each daily run picks the next unchecked items.

## Release plan – v1.0 on 07/01/2027

Priority: **every feature complete and correct at go-live**, so the full feature set is kept and five days of quality work come before the release of **v1.0.0 on Thursday 07/01/2027**. One daily run (17:22, Asia/Ho_Chi_Minh) per row; each run takes the row for its date. If a feature row slips, the next run finishes it first and the dates after it (release included) move by the same number of days – quality days are never shortened and features are never dropped silently.

| Date | Run | Scope (done = checked in M9 / M10 below) |
|---|---|---|
| Fri 25/12 ✓ | 1 | Unit conversions – units in Excel import/export (a "Đơn vị quy đổi" column, e.g. `thùng:24:340000:mã; lốc:6:88000`, validated per row, pack prices need `prices.change`) |
| Sat 26/12 ✓ | 2 | Unit conversions – return single lon from a thùng on Trả hàng in the base unit (closes the unit-conversion item) |
| Sun 27/12 ✓ | 3 | Promotions 1/3 – domain + application: `Promotion` (time-limited price, buy X get Y, combo price; active window, days/hours), pricing engine on a cart (best promotion per line, no stacking with a manual line discount), `promotions.manage`, audit, migration (SQLite + SQL Server) |
| Mon 28/12 ✓ | 4 | Promotions 2/3 – Khuyến mãi screen: list with status (sắp diễn ra / đang chạy / đã hết), edit dialog per type with product picker, stop early, MVP presenters + tests |
| Tue 29/12 | 5 | Promotions 3/3 – at the till: applied automatically in `PosCart`, shown on cart, receipt and customer screen, kept on invoice lines (returns refund the promoted price), "Khuyến mãi" in the revenue report |
| Wed 30/12 | 6 | Expiry 1/2 – lot + expiry date on goods receipt lines, stock by lot, FEFO consumption on sale/return/adjustment, migration |
| Thu 31/12 | 7 | Expiry 2/2 – "Sắp hết hạn" tab on Tồn kho, alert card on Tổng quan (days configurable in Cấu hình), FEFO hint, expired-goods write-off |
| Fri 01/01 | 8 | Barcode labels – in-store EAN-13 codes (prefix 20–29) for products without a manufacturer barcode, label sheet (A4 / 40×30 roll) with name + price, print preview. **Feature freeze after this run.** |
| Sat 02/01 | 9 | QA 1 – end-to-end business-day tests on a real SQLite database through the real services (no fakes): open shift → goods receipt (by case, with lots) → sales (cash, transfer, credit, packs, promotions, FEFO) → customer return → supplier return → debt collection and supplier payment → stock count → close shift → reports. Reconciliation checks: stock = sum of movements, lot stock = product stock, shift cash = float + cash in − cash out, revenue report = invoices − returns, debt ledgers balance, loyalty points replay |
| Sun 03/01 | 10 | QA 2 – Windows start-up and data safety: `--smoke-test` mode (build the host, create a fresh database and upgrade a database from the oldest schema, resolve every screen, dialog and presenter from DI, exit 0/1) run by CI on the published Windows exe; backup → restore round trip; performance check with 10.000 products / 100.000 invoices (POS scan, lists, reports within agreed times) |
| Mon 04/01 | 11 | QA 3 – business acceptance: `docs/NghiemThu.md`, a Vietnamese acceptance script per business area (steps + expected figures) for the store to run; audit of every business rule in this roadmap against code and tests, gaps fixed; role × permission matrix test (Admin, Quản lý, Thu ngân, Thủ kho see exactly their menus/actions). **Tag `v1.0.0-rc1`** – CI builds the installer for the store to try on its own machine (printer, scanner, customer screen) |
| Tue 05/01 | 12 | QA 4 – bug bash: edge cases (VND rounding, empty database, concurrent edits, very long names, Vietnamese input, closed shift mid-sale, power loss during checkout), error messages and logs reviewed; everything found fixed with a regression test |
| Wed 06/01 | 13 | QA 5 – fixes from the store's trial of rc1 (reported as GitHub issues on this repo), re-run the full suite + smoke test; `v1.0.0-rc2` only if something changed |
| Thu 07/01 | 14 | **Release v1.0.0** – version bump, README (install, default admin, features, architecture), user guide (`docs/HuongDanSuDung.md`), CHANGELOG release notes with known limitations, CI installer green, tag `v1.0.0`; daily runs stop |

**Go-live criteria for v1.0.0** (all must hold, otherwise the release moves): build and every test green on Linux and Windows CI; smoke test passes on a fresh and an upgraded database; all reconciliation checks pass; no open bug that loses money, stock or data; every item of `docs/NghiemThu.md` passed by the store on rc1/rc2.

Moved after v1.0 (backlog): banks missing from the VietQR list (needs an official BIN source).

## M1 – Foundation
- [x] Solution layout, `Directory.Build.props`, `.editorconfig`, `.gitignore`
- [x] Domain: base entities (`Entity`, `AuditableEntity`), `DomainException`, guards
- [x] Domain: identity (User with lockout, Role, permission catalog, system roles)
- [x] Domain: catalog (Category, Product with barcode/VAT/price/stock rules)
- [x] Domain: partners (Supplier, Customer + loyalty points, VN phone normalization)
- [x] Domain: audit log entity + action keys
- [x] Application: Result pattern, repository/UoW/current-user/password-hasher/audit abstractions
- [x] Application: VND formatting/parsing (vi-VN)
- [x] Test projects for Domain and Application (xUnit-compatible, dependency-free harness in `tests/GroceryPOS.Testing`)
- [x] Switch test harness to real xUnit packages (xunit 2.9, `dotnet test`)
- [x] Infrastructure: EF Core 8 DbContext (SQLite default, SQL Server switchable), configurations, initial migrations per provider, audit-column interceptor, persistence tests
- [x] Infrastructure: repositories, UnitOfWork, audit service, seed data (roles + default admin), `AddInfrastructure` DI wiring
- [x] Infrastructure: BCrypt password hasher
- [x] Infrastructure: Serilog (daily rolling + size-capped file, error-only file, current-user enricher, `AddGroceryLogging`)
- [x] FluentValidation validators for application DTOs (+ `AddApplication()` DI registration of use cases, session and validators)

## M2 – Authentication & authorization
- [x] AuthService: login, lockout after failed attempts, change password, logout (application layer)
- [x] Login form, change-password dialog (mandatory on first sign-in), session in app shell (`GroceryPOS.App`)
- [x] Permission-aware menus/buttons (sidebar filtered by permission, screen buttons disabled)
- [x] User management (`UserManagementService`: create with temporary password, edit name/role, reset password, unlock, activate/deactivate; privilege ceiling + last-administrator guard) and screen (Người dùng)
- [x] Role management (`RoleService`: custom roles, system names fixed, Admin locked, delete only unused roles) and permission matrix screen (Phân quyền: grouped rows, tri-state group toggles, highlighted unsaved changes)
- [x] MVP foundation: `GroceryPOS.Presentation` (`Presenter<TView>`, `IView`, `AddPresentation()`), presenter tests project; Danh mục list + edit dialog migrated as the reference
- [x] Migrate suppliers and customers to MVP (`Partners.SupplierListPresenter`/`SupplierEditPresenter`, `CustomerListPresenter`/`CustomerEditPresenter`; `IView.Confirm`, `FormInput` helpers, first invalid field focused)
- [x] Migrate products and users to MVP (`Catalog.ProductListPresenter`/`ProductEditPresenter` incl. Excel import/export and loss-price confirmation; `Users.UserListPresenter`/`UserEditPresenter`/`ResetPasswordPresenter`; `IView.ShowInfo`, red `Confirm(danger)`)
- [x] Migrate roles (Phân quyền matrix + role dialog) to MVP (`Users.RolePermissionPresenter`/`RoleEditPresenter`; unsaved-changes guard via `BaseUserControl.CanLeave` + `SidebarNav.ItemSelecting`)
- [x] Migrate the operational screens to MVP (~~inventory~~ ✓ Tồn kho + Điều chỉnh tồn kho, ~~purchasing list~~ ✓ Nhập hàng (`Purchasing.PurchasePresenter`; receipt editor still code-behind), ~~shifts~~ ✓ Ca làm việc (`Shifts.ShiftPresenter`; shift dialogs still code-behind), ~~supplier debt~~ ✓ Công nợ NCC (`Purchasing.SupplierDebtPresenter`; payment/return dialogs still code-behind), ~~settings~~ ✓ Cấu hình (`Settings.SettingsPresenter`, `SettingsFormState`; three-way merge on save), ~~backup~~ ✓ Sao lưu dữ liệu (`Backup.BackupPresenter`, `BackupHeader`/`BackupDetail`), ~~audit log~~ ✓ Nhật ký hệ thống (`Auditing.AuditLogPresenter`, `AuditLogCards`/`AuditLogDetail`; KPI cards filter exact action sets), ~~dashboard~~ ✓ Tổng quan (`Dashboard.DashboardPresenter`, `DashboardBoard`/`DashboardShiftCard`; last figures kept when a refresh fails), ~~reports~~ ✓ Báo cáo (`Reports.ReportsPresenter`, `RevenueBoard`/`BestSellerBoard`/`ProfitBoard`/`InventoryBoard`; newest inputs win, per-tab status), ~~returns~~ ✓ Trả hàng (`Sales.ReturnPresenter`, `ReturnScreenState`; picks kept on reload, shift re-checked before a cash refund), ~~POS~~ ✓ Bán hàng (`Sales.PosPresenter`, `PosBoard`/`PosShiftBar`; scans in order, F9 waits for pending scans, unpaid cart guarded on leave))
- [x] Migrate the remaining code-behind child dialogs to MVP (~~goods receipt editor~~ ✓ `Purchasing.GoodsReceiptEditorPresenter` (products re-read before posting, draft completed/cancelled elsewhere detected), ~~shift open/pay-in/close dialogs~~ ✓ `Shifts.OpenShiftPresenter`/`CashMovementPresenter`/`CloseShiftPresenter`, ~~supplier payment dialog~~ ✓ `Purchasing.SupplierPaymentPresenter` (debt re-checked before paying), ~~supplier return editor~~ ✓ `Purchasing.SupplierReturnEditorPresenter` (receipt / stock / debt re-read before posting), ~~POS price check~~ ✓ `Sales.PriceCheckPresenter` (newest scan wins, "3*mã" quantity, price re-read before adding), ~~parked orders list~~ ✓ `Sales.ParkedOrdersPresenter` (Xóa đơn cũ, unreadable list shown instead of crashing), ~~POS product search dialog~~ ✓ `Sales.ProductSearchPresenter` (newest search wins, Enter searches an unsearched term first, product re-read before picking, quantity editable))
- [x] Global exception handling + Serilog wiring in WinForms host (synchronous STA `Main`)

## M3 – UI component library (GroceryPOS.UI.Controls)
- [x] ThemeManager with color/font/spacing tokens, light/dark themes (WCAG-checked palettes, `Track(form)` live switching, font cache with icon-font fallback)
- [x] Rounded buttons (primary/secondary/danger/ghost, icon glyph, focus ring), icon text box with placeholder & validation state (error/warning/valid, helper text, Enter event for scanners)
- [x] Combo box (owner-drawn, accent-insensitive filter-as-you-type, `DataSource`/`ValueMember`), numeric/currency input (live vi-VN grouping, `25k` shortcut, ↑/↓ stepping, range clamp), date picker (dd/MM/yyyy + shortcuts, calendar drop-down, min/max), date-range presets for report filters; text box gained suffix and clickable trailing icon
- [x] Date-range picker control (`ModernDateRangePicker`: preset list + from/to + previous/next period, state in the tested `DateRangeSelection`)
- [x] Modern grid wrapper with paging/search/sorting (`ModernDataGrid`: in-memory or provider-paged data, debounced accent-insensitive search, header sort cycle, pager with page links + page size, typed column helpers, toolbar slot, empty state)
- [x] Card/panel (`ModernCard`, KPI `StatCard` with trend), sidebar navigation (`SidebarNav`: permission-filtered `NavMenu`, sections, badges, collapse to icons, keyboard), top bar (`TopBar`: title/breadcrumb, actions slot, notifications, theme toggle, user chip with avatar + menu), tab control (`ModernTabControl`: underline tabs, count badges, overflow arrows, cancelable `Selecting`, Ctrl+Tab), badge (`ModernBadge`, soft/solid, WCAG-checked)
- [x] Toast notifications (`Toaster`: queue with merge/×n, hover pause, action link, progress line), modal dialog (`ModernDialog`: themed `MessageBox` replacement, danger confirmations, details, dimmed owner via `ModalScrim`), loading overlay (`LoadingOverlay`: delayed/minimum-time spinner over a dimmed snapshot, input blocked) – all `MessageBox.Show` calls in the app migrated
- [x] BaseForm / BaseUserControl / BaseListView / BaseEditDialog (`UI.Controls.Forms`; tested `Forms/Core`: `LoadSequencer`, `DirtyTracker`, `FieldGrid`, `ListCommand<T>`; categories and suppliers migrated)
- [x] Migrate the remaining list screens and edit dialogs (products, customers, users, roles) to the base classes (Sản phẩm, Khách hàng, Người dùng on `BaseListView<T>`; product, customer, user, reset-password and role dialogs on `BaseEditDialog`; live gross margin under the selling price via the tested `PriceMargin`)
- [x] Migrate the remaining `ModernDialogForm` dialogs (shift open/pay-in/out/close, stock adjustment, supplier payment) to `BaseEditDialog` (`ModernDialogForm` removed; new `ModernSegmentedControl`, `FormNote`/`AddNote`, tested `CashMovementDraft` and `SupplierPaymentDraft`)

## M4 – Master data
- [x] Categories CRUD
- [x] Products CRUD (barcode, unit, prices, VAT, min stock) with price-change audit, price history, Excel import/export
- [x] Suppliers CRUD (`NCC0001` auto codes, MST validation, debt shown, cannot stop trading while debt is open)
- [x] Customers CRUD + loyalty points history (`KH000001` codes, unique phone, purchases/returns/voids replayed with running balance)

## M5 – Point of sale
- [x] Sale/SaleLine domain (discounts per line and per invoice, VAT split, payments)
- [x] Checkout use case (invoice numbering, stock deduction, loyalty earn/redeem, audit) + `ISaleRepository`
- [x] Void sale use case (restock, loyalty reversal, audit) and POS lookup (barcode/code scan, quick search, member by phone)
- [x] POS screen: barcode scan (`3*mã` quantity prefix), quick search (F3), cart with +/−/quantity/line discount/remove, invoice discount, member by phone + points redemption, cash/transfer/card, quick-cash buttons, change calculation, keyboard-first (F2–F9) – state in the tested `PosCart`
- [x] POS extras: park/resume orders (lưu tạm đơn, F10/F11; `ParkedOrderService` + JSON `IParkedOrderStore`, re-priced on resume), price check without selling (F12), customer-facing display (`CustomerDisplayState`, second monitor)
- [x] Loyalty earn/redeem at checkout (application layer + POS UI)
- [x] Receipt print preview (80mm/58mm): `ReceiptService` + pure `ReceiptFormatter` (fixed-width, NFC-safe), preview after checkout, Ctrl+P reprint marked BẢN IN LẠI + audit, store info from `Store` settings
- [x] Customer returns (phiếu trả `TH{yyMMdd}-{0001}`): partial/multiple returns per invoice, discount-aware refunds, restock or write-off, proportional loyalty reversal, return window (7 days; older needs `sales.void`), audit (application layer; UI pending)
- [x] Returns screen (Trả hàng): scan invoice, pick quantities, restock/write-off toggle, refund preview, cash refund needs an open shift, refund slip (`ReturnSheet`, `ReturnSlipFormatter`)
- [x] Shifts (ca `CA{yyMMdd}-{0001}`): open with float, pay-in/pay-out with reason, live X-report, close with count by denomination, variance (note required ≥ 5.000 ₫), cash left for next shift, supervisor view/force-close (`shifts.supervise`), audit (application layer; UI pending)
- [x] Shift screens: open-shift dialog (pre-filled float), pay-in/out dialog, close-shift count sheet + printable shift report; POS requires an open shift (checkout refuses without one; `CashCountSheet`, `ShiftReportFormatter`, Ca làm việc screen with history and Kết ca hộ)

## M6 – Inventory & purchasing
- [x] Goods receipt (phiếu nhập `PN{yyMMdd}-{0001}`): draft → complete/cancel, line + receipt discounts, moving weighted-average cost, optional new sell price, supplier debt, ledger + audit (application layer; UI pending)
- [x] Reorder suggestions from low-stock products (refill to 2× minimum)
- [x] Supplier payments (phiếu chi `PC{yyMMdd}-{0001}`, cash/transfer, cancel with reason restores debt), payables list, supplier debt ledger with opening/running/closing balance (`suppliers.pay`; application layer, UI pending)
- [x] Supplier returns (`TN{yyMMdd}-{0001}`): against a completed receipt (capped by remaining quantity and landed cost) or free; stock out at average cost, refund and/or debt offset, audit (application layer; UI pending)
- [x] Supplier debt & return screens (Công nợ NCC): payables list, pay dialog, payment history with cancel, debt ledger, supplier return editor (by receipt code or free) – state in `SupplierReturnSheet`
- [x] Goods receipt screens (Nhập hàng): receipt list with period/status/supplier filters and KPI cards, editor with barcode scan, catalog picker and reorder suggestions, live landed/average cost and margin preview (`GoodsReceiptDraft`), completion summary with below-cost warnings, cancel draft with reason
- [x] Stock adjustments with reason + audit, and stock counts (kiểm kê) with variance value (application layer; UI pending)
- [x] Stock movement ledger (`StockMovement`, written by checkout/void/adjust/count) + stock card query with opening/closing balance
- [x] Low-stock alerts query (out-of-stock first, shortage to minimum; UI pending)
- [x] Inventory screens (Tồn kho): stock list with value, low-stock tab with reorder suggestion, adjustment dialog (`StockAdjustmentDraft`), stock card window, stock count sheet with scanning (`StockCountSheet`)

## M7 – Reports & dashboard
- [x] Report queries (application layer): daily revenue with returns/voids/VAT/COGS/profit and tender split, best sellers (by quantity/revenue/profit, category filter, revenue share), profit by category, inventory value by category (cost/retail/potential profit, out/low/negative stock)
- [x] Dashboard query: today vs. yesterday, 7-day trend, sales by hour, top 5 products, low-stock (profit only with `reports.view`)
- [x] Report screens (Báo cáo): period picker, revenue KPIs vs. previous period + chart + table, best sellers, profit by category, inventory value; Excel export per tab or all tabs (`IReportExportService`, audited)
- [x] Report PDF export / print preview (A4 preview, print with page range, PDF via Microsoft Print to PDF, tested pagination)
- [x] Dashboard screen (KPI cards incl. own shift, 7-day chart, hourly chart, top products, low-stock list, quick actions, auto-refresh) + `BarChart` control
- [x] Audit log viewer (Nhật ký hệ thống): `IAuditLogService` + `IAuditLogRepository` (server-side filter/paging/LIKE search), `AuditCatalog` (Vietnamese names, groups, severities), KPI summary, detail card, Excel export (audited)

## M8 – Polish
- [x] Settings screen (Cấu hình: store info, receipt footer/paper with live preview, loyalty policy, sales rules; stored in `AppSettings`, audited; per-machine theme)
- [x] Database backup/restore (Sao lưu dữ liệu: manual + daily automatic backup at start-up with retention, file check, restore with safety copy and restart, copy to USB; `system.backup`, audited)
- [x] Installer/publish profile (`win-x64` self-contained single-file + `win-x64-framework` profiles, Inno Setup installer with upgrade-safe data, portable zip, `build/publish.ps1`/`publish.sh`; data folder outside Program Files via `AppDataLocation` with `appsettings.local.json` overlay and one-time move of the old database; single instance per data folder; Thông tin phần mềm dialog; app icon)
- [x] CI workflow (GitHub Actions: Linux build + tests, then windows-latest `publish.ps1` – tests, publish, Inno Setup installer – with installer/portable zip/test results uploaded as artifacts)
- [x] Layout pass 1: buttons never cut their caption (`ModernButton.AutoFitWidth`), responsive KPI rows (`StatCardRow`: equal widths, balanced wrapping, never cut off), KPI values shrink to fit, action/filter rows wrap (Tồn kho, Nhập hàng, Công nợ NCC, Ca làm việc, Báo cáo, Nhật ký, Tổng quan, Sao lưu, Thẻ kho, Sổ công nợ, Lịch sử tích điểm)
- [x] Layout pass 2 (~~grid toolbars wrap instead of cutting buttons off – POS cart~~ ✓, ~~POS prompts – số lượng, giảm giá, lưu tạm, in lại – self-laid-out on `BaseEditDialog`~~ ✓, ~~Kiểm tra giá and Thông tin phần mềm on `BaseEditDialog`, wrapping dialog footers~~ ✓, ~~Kết ca count sheet self-laid-out – `FormStack` / `FormColumns` / `FormCellRow`~~ ✓, ~~Đăng nhập / Đổi mật khẩu on `BaseEditDialog` + MVP (`Authentication.LoginPresenter` / `ChangePasswordPresenter`), `ModernPasswordBox`~~ ✓, ~~Lịch sử giá on MVP – `Catalog.PriceHistoryPresenter`, quick periods, KPI cards – and Kết quả nhập Excel on the tested `ImportSummaryBoard`~~ ✓, ~~Chi tiết phiếu nhập and Chi tiết phiếu trả hàng NCC on the shared `SlipDetailForm` with tested `GoodsReceiptDetailBoard` / `SupplierReturnDetailBoard`~~ ✓, ~~Kiểm kê kho on MVP – `Inventory.StockCountPresenter`, KPI cards, Tất cả / Chưa đếm / Lệch / Khớp filter, stock re-read before completing, side panel on `FormStack`~~ ✓, ~~Màn hình khách on the tested `CustomerDisplayScene` – type scaled to the window, side-by-side on wide screens, as many newest lines as fit, payment summary after checkout, F11 / double-click full screen~~ ✓)

## M9 – Store operations (next)
- [x] Customer credit (bán nợ / ghi sổ) – application layer: credit limit per customer, checkout partly or fully on account (`sales.credit`, limit checked), debt journal (`CustomerDebtTransaction`) with ledger, phiếu thu nợ `PT{yyMMdd}-{0001}` (cash into the open shift as a pay-in, cancel with reason takes it back out), nợ cũ / corrections with reason, void and returns take the invoice's unpaid part off the debt before paying money back (`customers.collect`, `customers.credit`; UI pending)
- [x] Công nợ KH screen: receivables (over-limit in red, last activity), Thu nợ dialog (re-reads the debt, cash into the open shift or transfer), Phiếu thu nợ tab with cancel + reason, Sổ công nợ, Hạn mức & công nợ dialog (limit, nợ cũ / giảm nợ with reason) also on Khách hàng with a Công nợ column (`CustomerDebtPresenter`, `CustomerCollectionPresenter`, `CustomerCreditPresenter`)
- [x] Customer credit at the till: "Ghi nợ phần chưa trả" (Ctrl+G) at POS checkout with part payment by any method, hạn mức / đang nợ / còn được nợ and the minimum prepayment when over the limit; debt on the customer screen and receipt (with signature line); "Ghi nợ" in the revenue report, Excel export and shift report; returns set against debt reduce the shift's doanh thu thuần
- [x] Unit conversions (thùng / lốc / lon) – selling: up to 4 conversion units per product with whole factor, own barcode and price (`ProductUnit`, `ProductUnitService`, Đơn vị quy đổi dialog on Sản phẩm); scan a case barcode or Ctrl+U at the till; stock, voids, returns and best sellers in the base unit; unit kept on invoices, receipts and parked orders
- [x] Unit conversions – goods receipts: scan the case barcode or Ctrl+U on the editor to receive by the thùng / lốc at the cost per case; stock, moving-average cost and new shelf price in the base unit; unit and factor kept on the line (`GoodsReceiptLine.UnitFactor` / `BaseUnit`, migration `AddGoodsReceiptUnits`); a pack resized meanwhile blocks posting; returns against such a receipt offered in the base unit at the landed cost per can
- [x] Unit conversions – supplier returns by the thùng / lốc: case barcode or Ctrl+U on the return editor, a case received by the case capped at its exact landed cost (`GoodsReceiptLine.LandedCostOf`), earlier returns and stock counted in the base unit, unit and factor kept on the line (`SupplierReturnLine.UnitFactor` / `BaseUnit`, migration `AddSupplierReturnUnits`); a pack resized meanwhile blocks the return (sheet) and is refused (service)
- [x] Unit conversions – purchase price per case remembered per supplier: the supplier's last price per product and unit (completed receipts, past 365 days, same pack size) pre-filled on the goods receipt editor when the supplier is chosen or a line added / switched with Ctrl+U; typed prices kept; Lần trước column and % vs last time (`IGoodsReceiptService.GetSupplierPricesAsync`, `SupplierPrice`, `GoodsReceiptPriceSource`)
- [x] Unit conversions – extras: ~~return single lon from a thùng in the base unit on Trả hàng~~ ✓ (Ctrl+U / "Trả theo lon" on a line sold by the pack; the invoice line counts returns in base units – `SaleLine.ReturnedBaseQuantity`, migration `TrackSaleReturnsInBaseUnits` converts earlier returns typed as a fraction of the case; refund = share of the line by base units, the last can refunds the rest to the đồng; return line recorded in the base unit at the cost of one can; a fraction of a case typed is picked in cans, picks over the whole cases left fall back to cans; base unit unknown (product gone) → returns by the case only), ~~units in Excel import/export~~ ✓ ("Đơn vị quy đổi" column `lốc:6:88000; thùng:24:340000:mã`, blank = keep, `-` = remove; `ProductUnitsCell` parses and checks each cell before the row is written, a bad cell fails only its row; new packs or pack size/price changes need `prices.change` for the whole file; pack barcodes owned by another product refused; packs typed at a loss or dearer than singles saved and flagged in amber), ~~reminder to review pack prices when the base price changes~~ ✓ (`PackPriceReview`: after saving a new base price on Sản phẩm, packs dearer than singles, at a loss or with a much wider discount are listed with a suggested price and Đơn vị quy đổi opens on request; Excel import flags those rows in amber with a copy button)
- [ ] Promotions (khuyến mãi): time-limited price, buy X get Y, combo price; applied automatically at checkout and shown on receipt and customer screen – ~~domain + application~~ ✓ (`Promotion` / `PromotionItem` / `PromotionSchedule` with dates, weekdays and a daily time window; `PromotionEngine`: no stacking with a manual line discount, one promotion per product chosen by largest saving, lon + thùng counted together in base units, free units valued at the average price paid, savings allocated to the đồng; `IPromotionService` create / update / stop / list / rules for today, `promotions.manage`, audit `promotion.*`, migration `AddPromotions` SQLite + SQL Server also granting the built-in Quản lý role), ~~Khuyến mãi screen~~ ✓ (`Promotions.PromotionListPresenter` / `PromotionEditPresenter`: live status incl. ngoài khung giờ / nghỉ hôm nay, filter, type chosen first, edit / view / copy, stop or cancel early; dialog per type with product search, Giảm % for all lines, mua/tặng slots, combo price, live saving and below-cost check confirmed in red), at the till
- [ ] Expiry tracking (hạn sử dụng): lot/expiry on goods receipt, near-expiry alerts on Tổng quan and Tồn kho, FEFO hint on stock out
- [x] Transfer payment QR (VietQR): bank account on Cấu hình › Chuyển khoản with a live code to test, code with the amount on the customer screen and at the counter (Ctrl+Q), code to pay the debt on credit receipts (`Application.Payments`: `VietQr`, `VietQrBanks`, `TransferQr`, `QrMatrix`)
- [ ] Banks missing from the VietQR list (CIMB, Cake, Ubank, Timo, …) once their BINs are confirmed with an official source *(after v1.0)*
- [ ] Barcode label printing for products without a manufacturer barcode (in-store codes, price labels)

## M10 – Quality & release v1.0 (07/01/2027)
- [ ] QA 1: end-to-end business-day tests on real SQLite with reconciliation checks (stock, lots, shift cash, revenue, debts, loyalty)
- [ ] QA 2: `--smoke-test` start-up check in Windows CI (fresh + upgraded database, every screen resolved), backup/restore round trip, performance with 10.000 products / 100.000 invoices
- [ ] QA 3: Vietnamese acceptance script `docs/NghiemThu.md`, business-rule audit, role × permission matrix test, tag `v1.0.0-rc1`
- [ ] QA 4: bug bash (edge cases, error handling, logs) with regression tests
- [ ] QA 5: fixes from the store's rc1 trial, full re-run
- [ ] Version 1.0.0, README and user guide `docs/HuongDanSuDung.md`, release notes with known limitations, CI installer green, tag `v1.0.0`
