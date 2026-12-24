using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Orders;

public partial class PurchaseOrderFromRequisitionCreate
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter, EditorRequired] public IReadOnlyList<PurchaseRequisition> Requisitions { get; set; } = [];

    [Parameter, EditorRequired] public IEnumerable<BusinessPartner> Suppliers { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<PaymentTerms> Terms { get; set; } = [];

    [Parameter] public IReadOnlyList<TaxCode> TaxCodes { get; set; } = [];

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public Guid? RequisitionPreselect { get; set; }

    [Parameter] public EventCallback<PurchaseOrder> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private ApiProblem? _actionProblem;
    private bool _busy;
    private Guid? _orderRequisitionId;
    private Guid? _orderSupplierId;
    private string _orderCurrency = "";
    private string _orderTerms = "";
    private string _orderMirrorSalesOrderId = "";
    private string _orderPromisedDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(14)).ToString("yyyy-MM-dd");
    private List<OrderLineDraft> _orderDraftLines = [];
    private Guid? _appliedRequisitionPreselect;
    private bool _openPanel;

    protected override Task OnParametersSetAsync()
    {
        if (string.IsNullOrWhiteSpace(_orderCurrency))
        {
            _orderCurrency = Currency;
        }

        if (RequisitionPreselect is not { } requisitionId || _appliedRequisitionPreselect == requisitionId)
        {
            return Task.CompletedTask;
        }

        var requisition = Requisitions.FirstOrDefault(x => x.Id == requisitionId && x.Status == "approved");

        if (requisition is null)
        {
            return Task.CompletedTask;
        }

        _appliedRequisitionPreselect = requisitionId;
        _orderRequisitionId = requisitionId;
        RequisitionForOrderChanged();
        _openPanel = true;
        return Task.CompletedTask;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_openPanel)
        {
            return;
        }

        _openPanel = false;
        await CircuitClosed.IgnoreAsync(() => JS.InvokeVoidAsync("mwShell.openCreatePanel", "create-po-requisition").AsTask());
    }

    private void RequisitionForOrderChanged()
    {
        _orderDraftLines = [];

        if (_orderRequisitionId is not { } requisitionId)
        {
            return;
        }

        var requisition = Requisitions.FirstOrDefault(x => x.Id == requisitionId);

        if (requisition is null)
        {
            return;
        }

        _orderDraftLines = requisition.Lines
            .OrderBy(x => x.LineNumber)
            .Select(x => new OrderLineDraft
            {
                ItemId = x.ItemId,
                Quantity = x.Quantity.Amount.ToString("0.000000", CultureInfo.InvariantCulture),
                Uom = x.Quantity.Uom,
                UnitPrice = "",
                EstimatedUnitPrice = x.EstimatedUnitPrice.AmountValue.ToString("0.0000", CultureInfo.InvariantCulture),
                TaxCode = "",
            })
            .ToList();
    }

    private async Task CreateOrderAsync()
    {
        _actionProblem = null;

        if (_orderRequisitionId is not { } requisitionId
            || _orderSupplierId is not { } supplierId)
        {
            _actionProblem = Missing("purchaseOrder", UiText.T("Choose an approved requisition and a supplier."));
            return;
        }

        var requisition = Requisitions.FirstOrDefault(x => x.Id == requisitionId);

        if (requisition is null)
        {
            _actionProblem = Missing("source.documentId", UiText.T("The requisition is no longer in this list."));
            return;
        }

        if (_orderDraftLines.Count == 0)
        {
            _actionProblem = Missing("lines", UiText.T("The requisition has no lines."));
            return;
        }

        var currency = _orderCurrency.Trim().ToUpperInvariant();

        if (currency.Length != 3)
        {
            _actionProblem = Missing("currency", UiText.T("Enter a three-letter currency code."));
            return;
        }

        var lines = new List<Dictionary<string, object?>>();

        foreach (var draft in _orderDraftLines)
        {
            var line = new Dictionary<string, object?>
            {
                ["itemId"] = draft.ItemId,
                ["quantity"] = new { value = draft.Quantity, uom = draft.Uom },
                ["taxCode"] = draft.TaxCode.Trim(),
                ["promisedDate"] = _orderPromisedDate,
            };

            if (!string.IsNullOrWhiteSpace(draft.UnitPrice))
            {
                if (!TryMoney(draft.UnitPrice, out var unitPrice))
                {
                    _actionProblem = Missing("lines.unitPrice", UiText.T("Enter a unit price of zero or more on every line."));
                    return;
                }

                line["unitPrice"] = new { amount = unitPrice, currency };
            }

            lines.Add(line);
        }

        var supplierPartner = Suppliers.FirstOrDefault(x => x.Id == supplierId);
        Guid? counterpartId = supplierPartner?.LegalEntityId is { } linked && linked != EntityId ? linked : null;
        Guid? mirrorSalesOrderId = null;

        if (!string.IsNullOrWhiteSpace(_orderMirrorSalesOrderId))
        {
            if (!Guid.TryParse(_orderMirrorSalesOrderId.Trim(), out var parsedMirror))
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
                supplierId,
                counterpartLegalEntityId = counterpartId,
                intercompanySalesOrderId = mirrorSalesOrderId,
                currency,
                source = new
                {
                    type = "purchase_requisition",
                    documentId = requisition.Id,
                    documentNumber = requisition.DocumentNumber,
                },
                paymentTermsCode = NullIfEmpty(_orderTerms),
                promisedDate = _orderPromisedDate,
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
        _orderRequisitionId = null;
        _orderDraftLines = [];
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

        public string EstimatedUnitPrice { get; set; } = "";

        public string TaxCode { get; set; } = "";
    }
}
