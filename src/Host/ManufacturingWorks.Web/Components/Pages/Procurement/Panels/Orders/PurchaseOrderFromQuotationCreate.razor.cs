using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Orders;

public partial class PurchaseOrderFromQuotationCreate
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter, EditorRequired] public IEnumerable<(Rfq Rfq, Guid SupplierQuotationId, Guid SupplierId, int LineCount)> Quotations { get; set; } = [];

    [Parameter, EditorRequired] public IEnumerable<BusinessPartner> Suppliers { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<PaymentTerms> Terms { get; set; } = [];

    [Parameter] public IReadOnlyList<TaxCode> TaxCodes { get; set; } = [];

    [Parameter, EditorRequired] public string Currency { get; set; } = "";

    [Parameter] public EventCallback<PurchaseOrder> OnCreated { get; set; }

    [Parameter] public Guid? Preselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private ApiProblem? _actionProblem;
    private bool _busy;
    private Guid? _orderQuotationId;
    private List<OrderLineDraft> _awardDraftLines = [];
    private string _awardCurrency = "";
    private string _awardTerms = "";
    private string _awardMirrorSalesOrderId = "";
    private string _awardPromisedDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(14)).ToString("yyyy-MM-dd");
    private bool _preselectApplied;
    private bool _pendingOpen;

    protected override void OnParametersSet()
    {
        if (string.IsNullOrWhiteSpace(_awardCurrency))
        {
            _awardCurrency = Currency;
        }

        if (_preselectApplied || Preselect is not { } quotationId)
        {
            return;
        }

        if (!Quotations.Any(option => option.SupplierQuotationId == quotationId))
        {
            return;
        }

        _preselectApplied = true;
        _orderQuotationId = quotationId;
        OrderQuotationChanged();
        _pendingOpen = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_pendingOpen)
        {
            return;
        }

        _pendingOpen = false;
        await JS.InvokeVoidAsync("mwShell.openCreatePanel", "create-po-quotation");
    }

    private void OrderQuotationChanged()
    {
        _awardDraftLines = [];
        _awardCurrency = Currency;

        if (_orderQuotationId is not { } quotationId)
        {
            return;
        }

        var option = Quotations.FirstOrDefault(x => x.SupplierQuotationId == quotationId);

        if (option.Rfq is null)
        {
            return;
        }

        foreach (var line in option.Rfq.Lines)
        {
            var quotation = option.Rfq.Quotations.FirstOrDefault(x =>
                x.SupplierQuotationId == quotationId && x.RfqLineId == line.Id);

            if (quotation is null)
            {
                continue;
            }

            _awardDraftLines.Add(new OrderLineDraft
            {
                ItemId = line.ItemId,
                Quantity = line.Quantity.Value,
                Uom = line.Quantity.Uom,
                UnitPrice = quotation.UnitPrice.Amount,
                TaxCode = "",
            });
        }
    }

    private async Task CreateOrderFromQuotationAsync()
    {
        _actionProblem = null;

        if (_orderQuotationId is not { } quotationId)
        {
            _actionProblem = Missing("supplierQuotationId", UiText.T("Choose a received supplier quotation."));
            return;
        }

        var option = Quotations.FirstOrDefault(x => x.SupplierQuotationId == quotationId);

        if (option.Rfq is null)
        {
            _actionProblem = Missing("supplierQuotationId", UiText.T("The quotation is no longer in this list."));
            return;
        }

        if (_awardDraftLines.Count == 0)
        {
            _actionProblem = Missing("lines", UiText.T("The quotation has no lines."));
            return;
        }

        var currency = _awardCurrency.Trim().ToUpperInvariant();

        if (currency.Length != 3)
        {
            _actionProblem = Missing("currency", UiText.T("Enter a three-letter currency code."));
            return;
        }

        if (!DateOnly.TryParse(_awardPromisedDate, CultureInfo.InvariantCulture, out _))
        {
            _actionProblem = Missing("promisedDate", UiText.T("Enter the promised date as yyyy-MM-dd."));
            return;
        }

        var lines = new List<object>();

        foreach (var draft in _awardDraftLines)
        {
            if (!decimal.TryParse(draft.Quantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0)
            {
                _actionProblem = Missing("lines.quantity", UiText.T("Enter a quantity greater than zero on every line."));
                return;
            }

            if (!TryMoney(draft.UnitPrice, out var unitPrice))
            {
                _actionProblem = Missing("lines.unitPrice", UiText.T("The quotation carries no unit price for a line."));
                return;
            }

            lines.Add(new
            {
                itemId = draft.ItemId,
                quantity = new { value = quantity.ToString("0.000000", CultureInfo.InvariantCulture), uom = draft.Uom },
                taxCode = draft.TaxCode.Trim(),
                promisedDate = _awardPromisedDate,
                unitPrice = new { amount = unitPrice, currency },
            });
        }

        var supplierPartner = Suppliers.FirstOrDefault(x => x.Id == option.SupplierId);
        Guid? counterpartId = supplierPartner?.LegalEntityId is { } linked && linked != EntityId ? linked : null;
        Guid? mirrorSalesOrderId = null;

        if (!string.IsNullOrWhiteSpace(_awardMirrorSalesOrderId))
        {
            if (!Guid.TryParse(_awardMirrorSalesOrderId.Trim(), out var parsedMirror))
            {
                _actionProblem = Missing("intercompanySalesOrderId", UiText.T("Enter the mirror sales order identifier, or leave it blank."));
                return;
            }

            if (counterpartId is null)
            {
                _actionProblem = Missing("intercompanySalesOrderId", UiText.T("Choose a supplier that represents another legal entity before linking a mirror order."));
                return;
            }

            mirrorSalesOrderId = parsedMirror;
        }

        _busy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            "purchase-orders",
            new
            {
                legalEntityId = EntityId,
                supplierId = option.SupplierId,
                counterpartLegalEntityId = counterpartId,
                intercompanySalesOrderId = mirrorSalesOrderId,
                currency,
                source = new
                {
                    type = "supplier_quotation",
                    documentId = option.SupplierQuotationId,
                    documentNumber = option.Rfq.DocumentNumber,
                },
                paymentTermsCode = NullIfEmpty(_awardTerms),
                promisedDate = _awardPromisedDate,
                lines,
            },
            idempotencyKey: NewKey("purchase_order"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        await OnCreated.InvokeAsync(result.Value);
        _orderQuotationId = null;
        _awardDraftLines = [];
    }

    private string SupplierLabel(Guid supplierId)
    {
        var supplier = Suppliers.FirstOrDefault(x => x.Id == supplierId);
        return supplier is null ? ShortId(supplierId) : $"{supplier.Code} · {supplier.Name}";
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryMoney(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return false;
        }

        formatted = value.ToString("0.0000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private sealed class OrderLineDraft
    {
        public Guid ItemId { get; set; }

        public string Quantity { get; set; } = "";

        public string Uom { get; set; } = "";

        public string UnitPrice { get; set; } = "";

        public string TaxCode { get; set; } = "";
    }
}
