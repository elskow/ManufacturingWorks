using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.SupplierInvoices;

public partial class SupplierInvoiceCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    private string _currency = "";
    private string _currencyParameter = "";

    private string EffectiveCurrency =>
        string.IsNullOrWhiteSpace(_currency) ? Currency : _currency.Trim().ToUpperInvariant();

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<TaxCode> TaxCodes { get; set; } = [];

    [Parameter] public EventCallback<SupplierInvoice> OnCreated { get; set; }

    [Inject] private IJSRuntime Js { get; set; } = null!;

    private bool CanLinkProcurement => Session.HasPermission("procurement.read");

    private Guid? _supplierInvoiceSupplierId;
    private string _supplierInvoiceNumber = "";
    private string _supplierInvoiceDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _supplierInvoiceDueDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private Guid? _purchaseOrderId;
    private Guid? _goodsReceiptId;
    private List<PurchaseOrder> _purchaseOrders = [];
    private List<GoodsReceipt> _goodsReceipts = [];
    private bool _referenceLoading;
    private ApiProblem? _referenceProblem;
    private int _referenceVersion;
    private List<SupplierInvoiceLineDraft> _supplierInvoiceLines = [new()];
    private string? _supplierInvoiceKey;

    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;

    private IEnumerable<BusinessPartner> Suppliers =>
        Partners.Where(x => x.IsActive && x.IsSupplier).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Item> ActiveItems =>
        Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<TaxCode> InputTaxCodes =>
        TaxCodes.Where(x => x.Active && x.Kind == "input").OrderBy(x => x.Code, StringComparer.Ordinal);

    private string DefaultInputTaxCode =>
        InputTaxCodes.Select(x => x.Code).FirstOrDefault() ?? "VATIN";

    private decimal PreviewNet => _supplierInvoiceLines.Sum(LineNet);

    private decimal PreviewTax => _supplierInvoiceLines.Sum(LineTax);

    private decimal PreviewGross => PreviewNet + PreviewTax;

    private IEnumerable<GoodsReceipt> AvailableGoodsReceipts =>
        _goodsReceipts.Where(receipt => _purchaseOrderId is not { } orderId || receipt.PurchaseOrderId == orderId);

    protected override void OnParametersSet()
    {
        if (!string.Equals(Currency, _currencyParameter, StringComparison.Ordinal))
        {
            _currencyParameter = Currency;
            _currency = Currency;
        }

        if (EntityId is { } entityId && _loadedEntityId != entityId)
        {
            _loadedEntityId = entityId;
            _problem = null;
            _supplierInvoiceSupplierId = null;
            _supplierInvoiceNumber = "";
            _purchaseOrderId = null;
            _goodsReceiptId = null;
            _purchaseOrders = [];
            _goodsReceipts = [];
            _referenceProblem = null;
            _referenceLoading = false;
            _referenceVersion++;
            _supplierInvoiceLines = [new()];
            _supplierInvoiceKey = null;
        }

        var inputTaxCode = DefaultInputTaxCode;

        foreach (var line in _supplierInvoiceLines.Where(x =>
            !TaxCodes.Any(taxCode => taxCode.Active && taxCode.Kind == "input" && taxCode.Code == x.TaxCode)))
        {
            line.TaxCode = inputTaxCode;
        }
    }

    private string? LineInvalid(string field) =>
        _problem?.Fields.Keys.Any(key => key.Contains(field, StringComparison.OrdinalIgnoreCase)) == true ? "true" : null;

    private decimal LineNet(SupplierInvoiceLineDraft line) => LineAmounts(line).Net;

    private decimal LineTax(SupplierInvoiceLineDraft line) => LineAmounts(line).Tax;

    private (decimal Net, decimal Tax, decimal Gross) LineAmounts(SupplierInvoiceLineDraft line)
    {
        if (!AccountingInputs.TryPositiveAmount(line.Quantity, out var quantity)
            || !AccountingInputs.TryPositiveMoney(line.UnitPrice, EffectiveCurrency, out var unitPrice))
        {
            return (0m, 0m, 0m);
        }

        var taxCode = TaxCodes.FirstOrDefault(x =>
            x.Active && x.Kind == "input" && string.Equals(x.Code, line.TaxCode, StringComparison.OrdinalIgnoreCase));
        var rate = taxCode?.Rate ?? 0m;
        var grossInput = decimal.Round(quantity * unitPrice, 4);

        if (taxCode?.IsInclusive == true)
        {
            var net = decimal.Round(grossInput / (1m + rate), 4);
            var tax = decimal.Round(grossInput - net, 4);
            return (net, tax, grossInput);
        }

        var exclusiveNet = grossInput;
        var exclusiveTax = decimal.Round(exclusiveNet * rate, 4);
        return (exclusiveNet, exclusiveTax, decimal.Round(exclusiveNet + exclusiveTax, 4));
    }

    private void SupplierInvoiceDateChanged()
    {
        if (DateOnly.TryParse(_supplierInvoiceDate, CultureInfo.InvariantCulture, out var invoiceDate))
        {
            _supplierInvoiceDueDate = invoiceDate.AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    private void AddSupplierInvoiceLine() =>
        _supplierInvoiceLines.Add(new SupplierInvoiceLineDraft { TaxCode = DefaultInputTaxCode });

    private void RemoveSupplierInvoiceLine(SupplierInvoiceLineDraft line)
    {
        if (line is null || _supplierInvoiceLines.Count <= 1)
        {
            return;
        }

        _supplierInvoiceLines.Remove(line);
    }

    private void SupplierLineItemChanged(SupplierInvoiceLineDraft line)
    {
        if (line.ItemId is { } itemId && Items.FirstOrDefault(x => x.Id == itemId) is { } item)
        {
            line.Uom = item.BaseUom;
        }
    }

    private async Task SupplierChangedAsync()
    {
        _purchaseOrderId = null;
        _goodsReceiptId = null;
        _purchaseOrders = [];
        _goodsReceipts = [];
        _referenceProblem = null;

        if (EntityId is not { } entityId
            || _supplierInvoiceSupplierId is not { } supplierId
            || !CanLinkProcurement)
        {
            _referenceVersion++;
            _referenceLoading = false;
            return;
        }

        var version = ++_referenceVersion;
        _referenceLoading = true;

        var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");

        if (version != _referenceVersion)
        {
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _referenceLoading = false;
            _referenceProblem = orders.Problem;
            return;
        }

        var eligibleOrders = orders.Value
            .Where(order => order.SupplierId == supplierId
                && order.Status is "issued" or "partially_received" or "fully_received")
            .OrderBy(order => order.DocumentNumber, StringComparer.Ordinal)
            .ToList();
        var receipts = await Api.GetAllAsync<GoodsReceipt>($"goods-receipts?legalEntityId={entityId}");

        if (version != _referenceVersion)
        {
            return;
        }

        _referenceLoading = false;

        if (!receipts.Ok || receipts.Value is null)
        {
            _purchaseOrders = eligibleOrders;
            _referenceProblem = receipts.Problem;
            return;
        }

        var orderIds = eligibleOrders.Select(order => order.Id).ToHashSet();
        _purchaseOrders = eligibleOrders;
        _goodsReceipts = receipts.Value
            .Where(receipt => orderIds.Contains(receipt.PurchaseOrderId))
            .OrderByDescending(receipt => receipt.ReceivedAt)
            .ToList();
    }

    private void PurchaseOrderChanged()
    {
        if (_goodsReceiptId is { } receiptId
            && _purchaseOrderId is { } orderId
            && _goodsReceipts.FirstOrDefault(receipt => receipt.Id == receiptId)?.PurchaseOrderId != orderId)
        {
            _goodsReceiptId = null;
        }
    }

    private async Task CreateSupplierInvoiceAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_supplierInvoiceSupplierId is not { } supplierId)
        {
            _problem = AccountingInputs.Missing("supplierId", UiText.T("Choose a supplier."));
            return;
        }

        var supplierInvoiceNumber = _supplierInvoiceNumber.Trim();

        if (supplierInvoiceNumber.Length == 0)
        {
            _problem = AccountingInputs.Missing("supplierInvoiceNumber", UiText.T("Enter the supplier invoice number."));
            return;
        }

        if (!DateOnly.TryParse(_supplierInvoiceDate, CultureInfo.InvariantCulture, out var invoiceDate))
        {
            _problem = AccountingInputs.Missing("invoiceDate", UiText.T("Enter the invoice date as yyyy-MM-dd."));
            return;
        }

        if (!DateOnly.TryParse(_supplierInvoiceDueDate, CultureInfo.InvariantCulture, out var dueDate))
        {
            _problem = AccountingInputs.Missing("dueDate", UiText.T("Enter the due date as yyyy-MM-dd."));
            return;
        }

        if (dueDate < invoiceDate)
        {
            _problem = AccountingInputs.Missing("dueDate", UiText.T("The due date must be on or after the invoice date."));
            return;
        }

        var currency = EffectiveCurrency;

        if (currency.Length != 3)
        {
            _problem = AccountingInputs.Missing("currency", UiText.T("Enter a three-letter currency code."));
            return;
        }

        var lines = new List<object>();

        foreach (var draft in _supplierInvoiceLines)
        {
            if (draft.ItemId is not { } itemId)
            {
                _problem = AccountingInputs.Missing("lines.itemId", UiText.T("Choose an item on every line."));
                return;
            }

            if (!AccountingInputs.TryPositiveAmount(draft.Quantity, out var quantity))
            {
                _problem = AccountingInputs.Missing("lines.quantity", UiText.T("Enter a quantity greater than zero on every line."));
                return;
            }

            var uom = draft.Uom.Trim();

            if (uom.Length == 0)
            {
                _problem = AccountingInputs.Missing("lines.uom", UiText.T("Enter a unit of measure on every line."));
                return;
            }

            if (!AccountingInputs.TryPositiveMoney(draft.UnitPrice, currency, out var unitPrice))
            {
                _problem = AccountingInputs.Missing("lines.unitPrice", UiText.T("Enter a unit price greater than zero on every line."));
                return;
            }

            var taxCode = draft.TaxCode.Trim().ToUpperInvariant();

            if (taxCode.Length == 0)
            {
                _problem = AccountingInputs.Missing("lines.taxCode", UiText.T("Choose a tax code on every line."));
                return;
            }

            lines.Add(new
            {
                itemId,
                quantity,
                uom,
                unitPrice = new { amount = unitPrice.ToString("0.0000", CultureInfo.InvariantCulture), currency },
                taxCode,
                accountRole = draft.AccountRole == "gr_ir" ? "gr_ir" : "expense",
                description = AccountingInputs.NullIfEmpty(draft.Description)
            });
        }

        if (lines.Count == 0)
        {
            _problem = AccountingInputs.Missing("lines", UiText.T("Add at least one line."));
            return;
        }

        _busy = true;
        _supplierInvoiceKey ??= AccountingInputs.NewKey("supplier_invoice");

        var result = await Api.PostAsync<SupplierInvoice>(
            "supplier-invoices",
            new
            {
                supplierId,
                supplierInvoiceNumber,
                legalEntityId = entityId,
                purchaseOrderId = _purchaseOrderId,
                goodsReceiptId = _goodsReceiptId,
                invoiceDate,
                dueDate,
                currency,
                lines
            },
            idempotencyKey: _supplierInvoiceKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _supplierInvoiceKey = null;
        _supplierInvoiceNumber = "";
        _purchaseOrderId = null;
        _goodsReceiptId = null;
        _supplierInvoiceLines = [new SupplierInvoiceLineDraft { TaxCode = DefaultInputTaxCode }];
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "create-supplier-invoice");
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed class SupplierInvoiceLineDraft
    {
        public Guid? ItemId { get; set; }

        public string Description { get; set; } = "";

        public string Quantity { get; set; } = "1";

        public string Uom { get; set; } = "";

        public string UnitPrice { get; set; } = "";

        public string TaxCode { get; set; } = "";

        public string AccountRole { get; set; } = "expense";
    }
}
