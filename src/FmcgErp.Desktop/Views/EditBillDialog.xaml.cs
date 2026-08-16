using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Ledger;
using FmcgErp.Domain;
using FmcgErp.Desktop.Localization;
using FmcgErp.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

/// <summary>One editable line — a thin, notifying wrapper so the grid's two-way bindings work.</summary>
public sealed class EditLineRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private decimal _quantity;
    private decimal _unitPrice;

    public int? ProductId { get; set; }
    public int? BatchId { get; set; }
    public bool IsQuickSale { get; set; }
    public BillLineOrigin Origin { get; set; } = BillLineOrigin.Catalog;
    public string ProductName { get; set; } = "";

    /// <summary>Carried untouched so editing a bill does not strip its translated item names.</summary>
    public string? ProductNameHindi { get; set; }
    public string? ProductNameTamil { get; set; }

    public string? HsnCode { get; set; }
    public string UomCode { get; set; } = "PCS";
    public decimal Mrp { get; set; }
    public decimal CostPrice { get; set; }
    public decimal GstRate { get; set; }
    public decimal CessRate { get; set; }
    public bool IsPriceInclusiveOfTax { get; set; } = true;

    public decimal Quantity
    {
        get => _quantity;
        set { _quantity = value; Raise(nameof(Quantity)); Raise(nameof(LineTotal)); }
    }

    public decimal UnitPrice
    {
        get => _unitPrice;
        set { _unitPrice = value; Raise(nameof(UnitPrice)); Raise(nameof(LineTotal)); }
    }

    /// <summary>
    /// An approximate preview only — the authoritative total is recomputed with full GST and
    /// bill-discount rules by <see cref="IBillHistoryService.EditAsync"/> when the save actually
    /// happens, so this can never drift into being the number that gets charged.
    /// </summary>
    public decimal LineTotal => Math.Round(Quantity * UnitPrice, 2);

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Edits a completed bill: lines, customer and tender can all change. Nothing here touches the
/// database directly — every field just feeds a <see cref="BillEditRequest"/> that
/// <see cref="IBillHistoryService"/> applies as one transaction, reversing the old stock and
/// balance impact and reapplying the new one.
/// </summary>
public partial class EditBillDialog : Window
{
    private readonly long _invoiceId;
    private readonly IBillHistoryService _history;
    private readonly IProductLookupService _lookup;
    private readonly ICustomerLedgerService _ledger;
    private readonly ISessionService _session;

    private readonly ObservableCollection<EditLineRow> _rows = new();
    private SalesInvoice? _invoice;
    private bool _loaded;

    public EditBillDialog(long invoiceId)
    {
        InitializeComponent();

        _invoiceId = invoiceId;
        _history = App.Services.GetRequiredService<IBillHistoryService>();
        _lookup = App.Services.GetRequiredService<IProductLookupService>();
        _ledger = App.Services.GetRequiredService<ICustomerLedgerService>();
        _session = App.Services.GetRequiredService<ISessionService>();

        LinesGrid.ItemsSource = _rows;

        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _invoice = await _history.GetDetailAsync(_session.CompanyId, _invoiceId);
        if (_invoice is null)
        {
            MessageBox.Show(this, Tr.Get("EditBill_NotFoundMsg"), Tr.Get("EditBill_Title"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            DialogResult = false;
            return;
        }

        if (_invoice.Status != InvoiceStatus.Completed)
        {
            MessageBox.Show(this, Tr.Get("EditBill_OnlyCompletedMsg"), Tr.Get("EditBill_Title"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            DialogResult = false;
            return;
        }

        TitleText.Text = string.Format(Tr.Get("EditBill_HeadingFormat"), _invoice.InvoiceNumber);

        var customers = await _ledger.GetPartiesAsync(_session.CompanyId, null, duesOnly: false);
        var items = new List<LedgerParty?> { null };
        items.AddRange(customers);
        CustomerBox.ItemsSource = items;
        CustomerBox.SelectedItem = _invoice.CustomerId is int cid
            ? customers.FirstOrDefault(c => c.Id == cid)
            : null;

        _rows.Clear();
        foreach (var line in _invoice.Lines.OrderBy(l => l.LineNumber))
        {
            _rows.Add(new EditLineRow
            {
                ProductId = line.ProductId,
                BatchId = line.BatchId,
                IsQuickSale = line.IsQuickSale,
                Origin = line.Origin,
                ProductName = line.ProductName,
                ProductNameHindi = line.ProductNameHindi,
                ProductNameTamil = line.ProductNameTamil,
                HsnCode = line.HsnCode,
                UomCode = line.UomCode,
                Mrp = line.Mrp,
                CostPrice = line.CostPrice,
                GstRate = line.GstRate,
                CessRate = line.CessRate,
                IsPriceInclusiveOfTax = line.IsPriceInclusiveOfTax,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
            });
        }

        var cash = _invoice.Payments.Where(p => p.Mode == PaymentMode.Cash).Sum(p => p.Amount);
        var online = _invoice.Payments.Where(p => p.Mode is PaymentMode.Upi or PaymentMode.BankTransfer
                                                             or PaymentMode.Card)
            .Sum(p => p.Amount);
        if (cash > 0m) CashBox.Text = cash.ToString("0.##");
        if (online > 0m) OnlineBox.Text = online.ToString("0.##");

        _loaded = true;
        UpdateTotals();
    }

    private void UpdateTotals()
    {
        if (!_loaded) return;

        var total = _rows.Sum(r => r.LineTotal);
        NewTotalText.Text = total.ToString("₹#,##0.00");

        var accounted = Parse(CashBox) + Parse(OnlineBox);
        var remaining = total - accounted;

        RemainingText.Text = remaining > 0m
            ? string.Format(Tr.Get("EditBill_RemainingOwe"), remaining, CustomerLabel())
            : remaining < 0m
                ? string.Format(Tr.Get("EditBill_RemainingOver"), Math.Abs(remaining))
                : Tr.Get("EditBill_FullyAccounted");
    }

    private string CustomerLabel() =>
        (CustomerBox.SelectedItem as LedgerParty)?.Name ?? _invoice?.CustomerName ?? Tr.Get("EditBill_DefaultCustomerLabel");

    private static decimal Parse(TextBox box) =>
        decimal.TryParse(box.Text, out var v) && v > 0m ? v : 0m;

    private void OnPaymentChanged(object sender, TextChangedEventArgs e) => UpdateTotals();

    private void OnLineCellEditEnding(object sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(UpdateTotals);

    private async void OnAddProductClick(object sender, RoutedEventArgs e) => await AddProductAsync();

    private async void OnAddProductKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await AddProductAsync();
    }

    private async Task AddProductAsync()
    {
        var text = AddProductBox.Text.Trim();
        AddErrorText.Visibility = Visibility.Collapsed;
        if (text.Length == 0) return;

        var warehouseId = _session.WarehouseId;
        var product = await _lookup.FindByBarcodeAsync(_session.CompanyId, warehouseId, text);

        if (product is null)
        {
            var results = await _lookup.SearchAsync(_session.CompanyId, warehouseId, text, limit: 1);
            product = results.FirstOrDefault();
        }

        if (product is null)
        {
            AddErrorText.Text = string.Format(Tr.Get("EditBill_ProductNotFound"), text);
            AddErrorText.Visibility = Visibility.Visible;
            return;
        }

        // Scanning the same item again is a quantity bump, not a second row — matches how the
        // till itself treats a rescan.
        var existing = _rows.FirstOrDefault(r => r.ProductId == product.Id);
        if (existing is not null)
        {
            existing.Quantity += 1m;
        }
        else
        {
            _rows.Add(new EditLineRow
            {
                ProductId = product.Id,
                ProductName = product.Name,
                ProductNameHindi = product.NameHindi,
                ProductNameTamil = product.NameTamil,
                HsnCode = product.HsnCode,
                UomCode = product.UomCode,
                Mrp = product.Mrp,
                CostPrice = product.PurchasePrice,
                GstRate = product.GstRate,
                Quantity = 1m,
                UnitPrice = product.Mrp,
            });
        }

        AddProductBox.Clear();
        AddProductBox.Focus();
        UpdateTotals();
    }

    private void OnRemoveLineClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: EditLineRow row })
        {
            _rows.Remove(row);
            UpdateTotals();
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_invoice is null) return;

        if (_rows.Count == 0)
        {
            MessageBox.Show(this,
                Tr.Get("EditBill_NoItemsMsg"),
                Tr.Get("EditBill_Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(ReasonBox.Text))
        {
            MessageBox.Show(this, Tr.Get("EditBill_NoReasonMsg"),
                Tr.Get("EditBill_Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var customer = CustomerBox.SelectedItem as LedgerParty;
        var newTotal = _rows.Sum(r => r.LineTotal);

        if (MessageBox.Show(this,
                string.Format(Tr.Get("EditBill_ConfirmEditMsg"), _invoice.GrandTotal, newTotal),
                Tr.Get("EditBill_ConfirmEditTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
        {
            return;
        }

        var payments = new List<BillDraftPayment>();
        if (Parse(CashBox) > 0m)
            payments.Add(new BillDraftPayment { Mode = PaymentMode.Cash, Amount = Parse(CashBox) });
        if (Parse(OnlineBox) > 0m)
            payments.Add(new BillDraftPayment { Mode = PaymentMode.Upi, Amount = Parse(OnlineBox) });

        if (payments.Sum(p => p.Amount) > newTotal)
        {
            MessageBox.Show(this, Tr.Get("EditBill_TooMuchEnteredMsg"),
                Tr.Get("EditBill_TooMuchEnteredTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (customer is null && payments.Sum(p => p.Amount) < newTotal)
        {
            MessageBox.Show(this,
                Tr.Get("EditBill_NoCustomerSelectedMsg"),
                Tr.Get("EditBill_NoCustomerSelectedTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveButton.IsEnabled = false;
        try
        {
            await _history.EditAsync(_session.CompanyId, _invoiceId, new BillEditRequest
            {
                CustomerId = customer?.Id,
                CustomerName = customer?.Name ?? Tr.Get("EditBill_CashCustomer"),
                CustomerMobile = customer?.Mobile,
                Lines = _rows.Select(r => new BillEditLine
                {
                    ProductId = r.ProductId,
                    BatchId = r.BatchId,
                    IsQuickSale = r.IsQuickSale || r.ProductId is null,
                    Origin = r.Origin,
                    ProductName = r.ProductName,
                    ProductNameHindi = r.ProductNameHindi,
                    ProductNameTamil = r.ProductNameTamil,
                    HsnCode = r.HsnCode,
                    UomCode = r.UomCode,
                    Quantity = r.Quantity,
                    UnitPrice = r.UnitPrice,
                    Mrp = r.Mrp,
                    CostPrice = r.CostPrice,
                    GstRate = r.GstRate,
                    CessRate = r.CessRate,
                    IsPriceInclusiveOfTax = r.IsPriceInclusiveOfTax,
                }).ToList(),
                Payments = payments,
                Reason = ReasonBox.Text.Trim(),
            }, _session.User?.Id, _session.User?.Role ?? UserRole.Cashier);

            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, string.Format(Tr.Get("EditBill_EditFailedMsg"), ex.Message),
                Tr.Get("EditBill_EditFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            SaveButton.IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
