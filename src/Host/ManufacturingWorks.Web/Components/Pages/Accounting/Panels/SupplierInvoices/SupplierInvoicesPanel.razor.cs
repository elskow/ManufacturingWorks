using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.SupplierInvoices;

public partial class SupplierInvoicesPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? PreselectDocument { get; set; }

    private List<SupplierInvoice> _supplierInvoices = [];
    private List<BusinessPartner> _partners = [];
    private List<Item> _items = [];
    private List<PurchaseOrder> _purchaseOrders = [];
    private List<GoodsReceipt> _goodsReceipts = [];
    private List<TaxCode> _taxCodes = [];
    private SupplierInvoice? _selectedInvoice;
    private MatchResult? _matchResult;
    private ApiProblem? _matchProblem;
    private bool _matchLoading;
    private int _matchVersion;
    private string _filter = "";
    private string? _statusFilter;
    private bool _busy;
    private bool _printBusy;
    private bool _exporting;
    private bool _preselectApplied;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadVersion;
    private bool _wasActive;

    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");
    private bool _canLedgerPost => Session.HasPermission("accounting.ledger.post");

    private IReadOnlyList<(string Status, int Count)> InvoiceStatusGroups =>
        _supplierInvoices
            .GroupBy(invoice => invoice.Status, StringComparer.Ordinal)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .OrderBy(item => Display.StatusRank(item.Status))
            .ThenBy(item => Display.Label(item.Status), StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<SupplierInvoice> FilteredInvoices
    {
        get
        {
            var token = _filter.Trim();

            return _supplierInvoices
                .Where(invoice => _statusFilter is null || invoice.Status == _statusFilter)
                .Where(invoice => token.Length == 0
                    || invoice.DocumentNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || invoice.SupplierInvoiceNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || PartnerLabel(invoice.SupplierId).Contains(token, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        var entityChanged = _loadedEntityId != entityId;

        if (!entityChanged && !(Active && !_wasActive))
        {
            _wasActive = Active;
            return;
        }

        _wasActive = Active;

        if (entityChanged)
        {
            _loadedEntityId = entityId;
            _actionProblem = null;
            _success = null;
            _supplierInvoices = [];
            _purchaseOrders = [];
            _goodsReceipts = [];
            _selectedInvoice = null;
            _matchResult = null;
            _matchProblem = null;
            _matchLoading = false;
            _matchVersion++;
            _statusFilter = null;
            _filter = "";
            _preselectApplied = false;
        }

        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _pageProblem = null;

        var invoices = await Api.GetAllAsync<SupplierInvoice>($"supplier-invoices?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!invoices.Ok || invoices.Value is null)
        {
            _pageProblem = invoices.Problem;
            return;
        }

        _supplierInvoices = invoices.Value
            .OrderByDescending(x => x.InvoiceDate)
            .ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        if (_partners.Count == 0)
        {
            var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");

            if (version != _loadVersion)
            {
                return;
            }

            if (!partners.Ok || partners.Value is null)
            {
                _actionProblem = partners.Problem;
                return;
            }

            _partners = partners.Value;
        }

        if (_canSubledgerManage && _items.Count == 0)
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (version != _loadVersion)
            {
                return;
            }

            if (!items.Ok || items.Value is null)
            {
                _actionProblem = items.Problem;
                return;
            }

            _items = items.Value;
        }

        if (_purchaseOrders.Count == 0 && _supplierInvoices.Any(x => x.PurchaseOrderId is not null))
        {
            var purchaseOrders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");

            if (version != _loadVersion)
            {
                return;
            }

            if (purchaseOrders.Ok && purchaseOrders.Value is not null)
            {
                _purchaseOrders = purchaseOrders.Value;
            }
        }

        if (_goodsReceipts.Count == 0 && _supplierInvoices.Any(x => x.GoodsReceiptId is not null))
        {
            var goodsReceipts = await Api.GetAllAsync<GoodsReceipt>($"goods-receipts?legalEntityId={entityId}");

            if (version != _loadVersion)
            {
                return;
            }

            if (goodsReceipts.Ok && goodsReceipts.Value is not null)
            {
                _goodsReceipts = goodsReceipts.Value;
            }
        }

        if (_canSubledgerManage)
        {
            var taxCodes = await Api.GetAllAsync<TaxCode>($"tax-codes?legalEntityId={entityId}");

            if (version != _loadVersion)
            {
                return;
            }

            if (!taxCodes.Ok || taxCodes.Value is null)
            {
                _actionProblem = taxCodes.Problem;
                return;
            }

            _taxCodes = taxCodes.Value;
        }

        ApplyPreselect();

        if (_selectedInvoice is { } selected)
        {
            _selectedInvoice = _supplierInvoices.FirstOrDefault(x => x.Id == selected.Id) ?? selected;
        }

        await LoadMatchAsync(_selectedInvoice?.Id);
    }

    private void ApplyPreselect()
    {
        if (_preselectApplied || PreselectDocument is not { } preselect)
        {
            return;
        }

        _preselectApplied = true;
        _selectedInvoice = _supplierInvoices.FirstOrDefault(invoice => invoice.Id == preselect);
    }

    private async Task ExportInvoicesAsync()
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        try
        {
            var headers = new[] { UiText.T("Number"), UiText.T("Supplier"), UiText.T("Supplier invoice"), UiText.T("Invoice date"), UiText.T("Due date"), UiText.T("Status"), UiText.T("Currency"), UiText.T("Net"), UiText.T("Tax"), UiText.T("Gross"), UiText.T("Outstanding"), UiText.T("Duplicate") };
            var rows = FilteredInvoices
                .Select(invoice => (IReadOnlyList<string>)new[]
                {
                    invoice.DocumentNumber,
                    PartnerLabel(invoice.SupplierId),
                    invoice.SupplierInvoiceNumber,
                    invoice.InvoiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    invoice.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    invoice.Status,
                    invoice.Currency,
                    Display.Money(invoice.NetAmount),
                    Display.Money(invoice.TaxAmount),
                    Display.Money(invoice.GrossAmount),
                    Display.Money(invoice.OutstandingAmount),
                    invoice.Duplicate ? UiText.T("Yes") : UiText.T("No"),
                })
                .ToList();
            await CsvExport.DownloadAsync(JS, "supplier-invoices", headers, rows);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task StatusFilterChanged(string? status)
    {
        _statusFilter = status;
        await Task.CompletedTask;
    }

    private string PartnerLabel(Guid partnerId) => AccountingInputs.PartnerLabel(_partners, partnerId);

    private string ItemLabel(Guid itemId) =>
        _items.FirstOrDefault(item => item.Id == itemId) is { } item ? $"{item.Code} · {item.Name}" : AccountingInputs.ShortId(itemId);

    private string PurchaseOrderLabel(Guid purchaseOrderId) =>
        _purchaseOrders.FirstOrDefault(order => order.Id == purchaseOrderId)?.DocumentNumber ?? $"PO {AccountingInputs.ShortId(purchaseOrderId)}";

    private string GoodsReceiptLabel(Guid goodsReceiptId) =>
        _goodsReceipts.FirstOrDefault(receipt => receipt.Id == goodsReceiptId)?.Number ?? $"GR {AccountingInputs.ShortId(goodsReceiptId)}";

    private string InvoiceNumber(Guid invoiceId) =>
        _supplierInvoices.FirstOrDefault(invoice => invoice.Id == invoiceId)?.DocumentNumber ?? AccountingInputs.ShortId(invoiceId);

    private bool IsOverdue(SupplierInvoice invoice) =>
        invoice.OutstandingAmount.AmountValue > 0
        && invoice.Status is "posted" or "partially_paid"
        && invoice.DueDate < DateOnly.FromDateTime(DateTime.UtcNow);

    private string DueIndicator(SupplierInvoice invoice)
    {
        if (invoice.Status == "draft")
        {
            return UiText.T("Not posted");
        }

        if (invoice.OutstandingAmount.AmountValue <= 0)
        {
            return UiText.T("Settled");
        }

        var days = DateOnly.FromDateTime(DateTime.UtcNow).DayNumber - invoice.DueDate.DayNumber;
        return days > 0
            ? UiText.T(days == 1 ? "{0} day overdue" : "{0} days overdue", days)
            : days == 0
                ? UiText.T("Due today")
                : UiText.T(-days == 1 ? "Due in {0} day" : "Due in {0} days", -days);
    }

    private bool CanPaySupplierInvoice(SupplierInvoice invoice) =>
        _canSubledgerManage
        && _canLedgerPost
        && invoice.Status is "posted" or "partially_paid"
        && invoice.OutstandingAmount.AmountValue > 0;

    private static string MatchBadgeClass(string status) =>
        status is "matched" or "passed"
            ? "border-success-line bg-success-bg text-success"
            : "border-danger-line bg-danger-bg text-danger-text";

    private string ActorLabel(Guid? userId) =>
        userId is null
            ? "—"
            : userId == Session.UserId
                ? UiText.T("You")
                : AccountingInputs.ShortId(userId.Value);

    private async Task LoadMatchAsync(Guid? supplierInvoiceId)
    {
        var version = ++_matchVersion;
        _matchResult = null;
        _matchProblem = null;

        if (supplierInvoiceId is not { } id || !Session.HasPermission("procurement.read"))
        {
            _matchLoading = false;
            return;
        }

        _matchLoading = true;

        var result = await Api.GetAsync<MatchResult>($"supplier-invoices/{id}/match-result");

        if (version != _matchVersion)
        {
            return;
        }

        _matchLoading = false;

        if (!result.Ok || result.Value is null)
        {
            if (result.Status != 404)
            {
                _matchProblem = result.Problem;
            }

            return;
        }

        _matchResult = result.Value;
    }

    private async Task OpenInvoiceAsync(SupplierInvoice invoice)
    {
        _selectedInvoice = invoice;
        await LoadMatchAsync(invoice.Id);
    }

    private void CloseInvoice()
    {
        _selectedInvoice = null;
        _matchVersion++;
        _matchResult = null;
        _matchProblem = null;
        _matchLoading = false;
    }

    private async Task PrintInvoiceAsync(SupplierInvoice invoice)
    {
        if (_printBusy)
        {
            return;
        }

        _printBusy = true;
        _actionProblem = null;
        _success = null;

        try
        {
            _actionProblem = await DocumentPrinter.PrintAsync(Api, JS, $"supplier-invoices/{invoice.Id}/document");

            if (_actionProblem is null)
            {
                _success = UiText.T("Opened printable document for {0}.", invoice.DocumentNumber);
            }
        }
        finally
        {
            _printBusy = false;
        }
    }

    private async Task PostSupplierInvoiceAsync(SupplierInvoice invoice)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<SupplierInvoice>(
            $"supplier-invoices/{invoice.Id}/post",
            idempotencyKey: AccountingInputs.NewKey("supplier_invoice_post"),
            ifMatch: invoice.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Supplier invoice {0} posted.", result.Value.DocumentNumber);
        await LoadAsync(invoice.LegalEntityId);
        _selectedInvoice = _supplierInvoices.FirstOrDefault(x => x.Id == result.Value.Id);
        await LoadMatchAsync(_selectedInvoice?.Id);
    }

    private async Task RecordSupplierPaymentAsync(SupplierInvoice invoice)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Chains.PaySupplierInvoiceAsync(invoice, CancellationToken.None);

        _busy = false;

        _selectedInvoice = null;
        await LoadAsync(invoice.LegalEntityId);

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Summary;
    }

    private async Task SupplierInvoiceCreatedAsync(SupplierInvoice invoice)
    {
        _success = invoice.Duplicate
            ? UiText.T("Supplier invoice {0} already exists.", invoice.DocumentNumber)
            : UiText.T("Supplier invoice {0} recorded as a draft.", invoice.DocumentNumber);
        await LoadAsync(invoice.LegalEntityId);
        _selectedInvoice = _supplierInvoices.FirstOrDefault(x => x.Id == invoice.Id);
        await LoadMatchAsync(_selectedInvoice?.Id);
    }
}
