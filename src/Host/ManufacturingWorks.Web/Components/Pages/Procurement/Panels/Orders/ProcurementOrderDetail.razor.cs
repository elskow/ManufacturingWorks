using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Orders;

public partial class ProcurementOrderDetail
{
    [Parameter, EditorRequired] public PurchaseOrder Order { get; set; } = default!;

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IEnumerable<BusinessPartner> Suppliers { get; set; } = [];

    [Parameter] public IReadOnlyList<PaymentTerms> Terms { get; set; } = [];

    [Parameter] public IReadOnlyList<TaxCode> TaxCodes { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<DocumentFlow.Step> Flow { get; set; } = [];

    [Parameter, EditorRequired] public string Supplier { get; set; } = "";

    [Parameter, EditorRequired] public string RaisedBy { get; set; } = "";

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback OnPrevious { get; set; }

    [Parameter] public EventCallback OnNext { get; set; }

    [Parameter] public bool HasReceipts { get; set; }

    [Parameter] public bool HasPrevious { get; set; }

    [Parameter] public bool HasNext { get; set; }

    [Parameter] public string? Position { get; set; }

    [Parameter] public EventCallback<PurchaseOrder> OnIssue { get; set; }

    [Parameter] public EventCallback<PurchaseOrder> OnCloseOrder { get; set; }

    [Parameter] public EventCallback<PurchaseOrder> OnInvoiceReceived { get; set; }

    [Parameter] public EventCallback<PurchaseOrder> OnReceiveAll { get; set; }

    [Parameter] public EventCallback<string> OnUpdated { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private ApiProblem? _actionProblem;
    private ApiProblem? _formProblem;
    private bool _actionBusy;
    private Guid? _orderId;

    private bool _rejecting;
    private string _rejectReason = "";
    private bool _rejectBusy;

    private bool _amending;
    private string _amendReason = "";
    private bool _amendBusy;
    private List<AmendLineDraft> _amendLines = [];

    private bool _waiving;
    private string _waiveReason = "";
    private bool _waiveBusy;
    private List<WaiveLineDraft> _waiveLines = [];

    private bool _revising;
    private bool _reviseBusy;
    private Guid? _reviseSupplierId;
    private string _reviseCurrency = "";
    private string _revisePaymentTerms = "";
    private string _revisePromisedDate = "";
    private List<ReviseLineDraft> _reviseLines = [];

    private bool _closing;
    private string _closeReason = "";
    private bool _closeBusy;
    private ApiProblem? _closeProblem;

    private bool _canReceiptPost => Session.HasPermission("procurement.receipt.post");
    private bool _canOrderManage => Session.HasPermission("procurement.order.manage");
    private bool _canOrderApprove => Session.HasPermission("procurement.order.approve");
    private bool _canOrderAmend => Session.HasPermission("procurement.po.amend");
    private bool _canReturnManage => Session.HasPermission("procurement.return.manage");
    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");
    private bool _canLedgerPost => Session.HasPermission("accounting.ledger.post");

    private bool CanIssue => _canOrderManage && Order.Status == "approved";

    private bool AwaitsApprover => _canOrderApprove
        && Order.CreatedBy == Session.UserId
        && Order.Status is "submitted" or "pending_approval";

    private bool CanApprove => _canOrderApprove
        && Order.Status == "pending_approval"
        && Order.CreatedBy != Session.UserId;

    private PurchaseOrderVersionHistory? _versionHistory;

    private ApiProblem? _historyProblem;

    protected override async Task OnParametersSetAsync()
    {
        if (_orderId == Order.Id)
        {
            return;
        }

        _orderId = Order.Id;
        _actionProblem = null;
        _formProblem = null;
        _rejecting = false;
        _amending = false;
        _waiving = false;
        _revising = false;
        _closing = false;
        _versionHistory = null;
        _historyProblem = null;

        var result = await Api.GetAsync<PurchaseOrderVersionHistory>($"purchase-orders/{Order.Id}/versions");

        if (!result.Ok || result.Value is null)
        {
            _historyProblem = result.Problem;
            return;
        }

        _versionHistory = result.Value;
    }

    private Task Close() => OnClose.InvokeAsync();

    private bool CanReceiveAll(PurchaseOrder order) =>
        _canReceiptPost
        && order.Status is "issued" or "partially_received"
        && order.Lines.Any(line => line.RemainingQuantity.Amount > 0);

    private bool CanInvoiceReceived(PurchaseOrder order) =>
        _canSubledgerManage
        && _canLedgerPost
        && order.Status is "partially_received" or "fully_received"
        && order.Lines.Any(line => line.ReceivedQuantity.Amount - line.InvoicedQuantity.Amount > 0);

    private bool CanReject(PurchaseOrder order) =>
        _canOrderApprove
        && order.Status is "submitted" or "pending_approval"
        && order.CreatedBy != Session.UserId;

    private bool CanSubmit(PurchaseOrder order) =>
        _canOrderManage && order.Status == "draft";

    private bool CanAmend(PurchaseOrder order) =>
        _canOrderAmend && order.Status is "approved" or "issued" or "partially_received";

    private bool CanRevise(PurchaseOrder order) =>
        _canOrderManage && order.Status is "draft" or "rejected";

    private bool _canOrderWaive => Session.HasPermission("procurement.po.waive");

    private bool CanWaive(PurchaseOrder order) =>
        _canOrderWaive
        && order.Status == "partially_received"
        && order.Lines.Any(line => line.RemainingQuantity.Amount > 0);

    private bool CanCancel(PurchaseOrder order) =>
        _canOrderManage
        && order.Status is "draft" or "rejected" or "submitted" or "approved" or "issued" or "partially_received"
        && !HasReceipts
        && order.Lines.All(line => line.ReceivedQuantity.Amount == 0);

    private bool CanCloseOrder(PurchaseOrder order) =>
        _canOrderApprove
        && order.Status is "partially_received" or "fully_received";

    private bool CanShortClose(PurchaseOrder order) =>
        CanCloseOrder(order) && order.Lines.Any(line => line.RemainingQuantity.Amount > 0);

    private bool CanCloseFullyReceived(PurchaseOrder order) =>
        CanCloseOrder(order) && order.Lines.All(line => line.RemainingQuantity.Amount == 0);

    private bool CanReturnOrder =>
        _canReturnManage
        && HasReceipts
        && Order.Status is "issued" or "partially_received" or "fully_received"
        && Order.Lines.Any(line => line.ReceivedQuantity.Amount > 0);

    private decimal InvoiceableSubtotal(PurchaseOrder order) =>
        order.Lines.Sum(line => Math.Max(0m, line.ReceivedQuantity.Amount - line.InvoicedQuantity.Amount) * line.UnitPrice.AmountValue);

    private async Task SubmitOrderAsync()
    {
        _actionProblem = null;
        _actionBusy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{Order.Id}/submit",
            ifMatch: Order.Version);

        _actionBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var message = result.Value.Status == "pending_approval"
            ? UiText.T("Purchase order {0} submitted and awaiting approval.", result.Value.DocumentNumber)
            : UiText.T("Purchase order {0} submitted and approved.", result.Value.DocumentNumber);
        await OnUpdated.InvokeAsync(message);
    }

    private async Task ApproveOrderAsync()
    {
        _actionProblem = null;
        _actionBusy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{Order.Id}/approve",
            ifMatch: Order.Version);

        _actionBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        await OnUpdated.InvokeAsync(UiText.T("Purchase order {0} approved.", result.Value.DocumentNumber));
    }

    private void BeginClose()
    {
        _actionProblem = null;
        _closeProblem = null;
        _closeReason = "";
        _closing = true;
    }

    private void CancelClose()
    {
        if (_closeBusy)
        {
            return;
        }

        _closing = false;
        _closeReason = "";
        _closeProblem = null;
    }

    private async Task ConfirmCloseAsync()
    {
        _closeProblem = null;

        if (string.IsNullOrWhiteSpace(_closeReason))
        {
            _closeProblem = Missing("reason", UiText.T("Enter a short-close reason."));
            return;
        }

        _closeBusy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{Order.Id}/close",
            new { reason = _closeReason.Trim() },
            ifMatch: Order.Version);

        _closeBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _closeProblem = result.Problem;
            return;
        }

        _closing = false;
        _closeReason = "";
        await OnUpdated.InvokeAsync(UiText.T("Purchase order {0} closed.", result.Value.DocumentNumber));
    }

    private async Task CancelOrderAsync()
    {
        _actionProblem = null;
        _actionBusy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{Order.Id}/cancel",
            ifMatch: Order.Version);

        _actionBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        await OnUpdated.InvokeAsync(UiText.T("Purchase order {0} cancelled.", result.Value.DocumentNumber));
    }

    private void BeginReject()
    {
        _actionProblem = null;
        _formProblem = null;
        _rejectReason = "";
        _rejecting = true;
    }

    private void CancelReject()
    {
        _rejecting = false;
        _rejectReason = "";
        _formProblem = null;
    }

    private async Task ConfirmRejectAsync()
    {
        if (string.IsNullOrWhiteSpace(_rejectReason))
        {
            _formProblem = Missing("reason", UiText.T("Enter the reason for rejecting the order."));
            return;
        }

        _rejectBusy = true;
        _formProblem = null;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{Order.Id}/reject",
            new { reason = _rejectReason.Trim() },
            ifMatch: Order.Version);

        _rejectBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _rejecting = false;
        _rejectReason = "";
        await OnUpdated.InvokeAsync(UiText.T("Purchase order {0} rejected.", result.Value.DocumentNumber));
    }

    private void BeginRevise()
    {
        _actionProblem = null;
        _formProblem = null;
        _reviseSupplierId = Order.SupplierId;
        _reviseCurrency = Order.Currency;
        _revisePaymentTerms = Order.PaymentTermsCode ?? "";
        _revisePromisedDate = Order.PromisedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _reviseLines = Order.Lines
            .OrderBy(line => line.LineNumber)
            .Select(line => new ReviseLineDraft
            {
                ItemId = line.ItemId,
                OriginalItemId = line.ItemId,
                Uom = line.Uom,
                Quantity = line.OrderedQuantity.Amount.ToString("0.000000", CultureInfo.InvariantCulture),
                UnitPrice = line.UnitPrice.AmountValue.ToString("0.0000", CultureInfo.InvariantCulture),
                TaxCode = line.TaxCode,
                PromisedDate = line.PromisedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            })
            .ToList();
        _revising = true;
    }

    private void CancelRevise()
    {
        if (_reviseBusy)
        {
            return;
        }

        _revising = false;
        _reviseLines = [];
        _formProblem = null;
    }

    private void AddReviseLine() =>
        _reviseLines.Add(new ReviseLineDraft { PromisedDate = _revisePromisedDate });

    private void RemoveReviseLine(ReviseLineDraft line)
    {
        if (_reviseLines.Count <= 1)
        {
            return;
        }

        _reviseLines.Remove(line);
    }

    private async Task ConfirmReviseAsync()
    {
        _formProblem = null;

        if (_reviseSupplierId is not { } supplierId)
        {
            _formProblem = Missing("supplierId", UiText.T("Choose a supplier."));
            return;
        }

        var currency = _reviseCurrency.Trim().ToUpperInvariant();

        if (currency.Length != 3)
        {
            _formProblem = Missing("currency", UiText.T("Enter a three-letter currency code."));
            return;
        }

        if (!DateOnly.TryParse(_revisePromisedDate, CultureInfo.InvariantCulture, out _))
        {
            _formProblem = Missing("promisedDate", UiText.T("Enter the promised date as yyyy-MM-dd."));
            return;
        }

        if (_reviseLines.Count == 0)
        {
            _formProblem = Missing("lines", UiText.T("Add at least one line."));
            return;
        }

        var lines = new List<object>();

        foreach (var line in _reviseLines)
        {
            if (line.ItemId is not { } itemId)
            {
                _formProblem = Missing("lines.itemId", UiText.T("Choose an item on every line."));
                return;
            }

            var item = Items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _formProblem = Missing("lines.itemId", UiText.T("An item is no longer in this list."));
                return;
            }

            if (!decimal.TryParse(line.Quantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0)
            {
                _formProblem = Missing("lines.quantity", UiText.T("Enter a quantity greater than zero on every line."));
                return;
            }

            if (!decimal.TryParse(line.UnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var unitPrice)
                || unitPrice < 0)
            {
                _formProblem = Missing("lines.unitPrice", UiText.T("Enter a unit price of zero or more on every line."));
                return;
            }

            if (!DateOnly.TryParse(line.PromisedDate, CultureInfo.InvariantCulture, out _))
            {
                _formProblem = Missing("lines.promisedDate", UiText.T("Enter a promised date on every line."));
                return;
            }

            if (line.TaxCode.Trim().Length > 32)
            {
                _formProblem = Missing("lines.taxCode", UiText.T("A tax code may not exceed 32 characters."));
                return;
            }

            lines.Add(new
            {
                itemId,
                quantity = new
                {
                    value = quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    uom = line.OriginalItemId == line.ItemId && !string.IsNullOrWhiteSpace(line.Uom) ? line.Uom : item.BaseUom,
                },
                taxCode = line.TaxCode.Trim(),
                promisedDate = line.PromisedDate,
                unitPrice = new
                {
                    amount = unitPrice.ToString("0.0000", CultureInfo.InvariantCulture),
                    currency,
                },
            });
        }

        _reviseBusy = true;

        var result = await Api.PutAsync<PurchaseOrder>(
            $"purchase-orders/{Order.Id}",
            new
            {
                legalEntityId = Order.LegalEntityId,
                supplierId,
                counterpartLegalEntityId = Order.CounterpartLegalEntityId,
                intercompanySalesOrderId = Order.IntercompanySalesOrderId,
                currency,
                source = new
                {
                    type = Order.Source.Type,
                    documentId = Order.Source.DocumentId,
                    documentNumber = Order.Source.DocumentNumber,
                },
                paymentTermsCode = string.IsNullOrWhiteSpace(_revisePaymentTerms) ? null : _revisePaymentTerms.Trim(),
                promisedDate = _revisePromisedDate,
                lines,
            },
            ifMatch: Order.Version);

        _reviseBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _revising = false;
        _reviseLines = [];
        await OnUpdated.InvokeAsync(UiText.T("Purchase order {0} revised to draft.", result.Value.DocumentNumber));
    }

    private void BeginAmend()
    {
        _actionProblem = null;
        _formProblem = null;
        _amendReason = "";
        _amendLines = Order.Lines
            .OrderBy(line => line.LineNumber)
            .Select(line => new AmendLineDraft
            {
                PurchaseOrderLineId = line.Id,
                LineNumber = line.LineNumber,
                ItemId = line.ItemId,
                Uom = line.Uom,
                OriginalQuantity = line.OrderedQuantity.Amount,
                OriginalUnitPrice = line.UnitPrice.AmountValue,
                OriginalPromisedDate = line.PromisedDate,
                Quantity = line.OrderedQuantity.Amount.ToString("0.000000", CultureInfo.InvariantCulture),
                UnitPrice = line.UnitPrice.AmountValue.ToString("0.0000", CultureInfo.InvariantCulture),
                PromisedDate = line.PromisedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            })
            .ToList();
        _amending = true;
    }

    private void CancelAmend()
    {
        _amending = false;
        _amendLines = [];
        _amendReason = "";
        _formProblem = null;
    }

    private async Task ConfirmAmendAsync()
    {
        _formProblem = null;

        if (string.IsNullOrWhiteSpace(_amendReason))
        {
            _formProblem = Missing("reason", UiText.T("Enter the reason for the amendment."));
            return;
        }

        var changed = new List<object>();

        foreach (var line in _amendLines)
        {
            var edit = new Dictionary<string, object>();

            if (!decimal.TryParse(line.Quantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0)
            {
                _formProblem = Missing("lines.orderedQuantity", UiText.T("Line {0}: enter an ordered quantity greater than zero.", line.LineNumber));
                return;
            }

            if (quantity != line.OriginalQuantity)
            {
                edit["orderedQuantity"] = new
                {
                    value = quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    uom = line.Uom,
                };
            }

            if (!decimal.TryParse(line.UnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var unitPrice)
                || unitPrice < 0)
            {
                _formProblem = Missing("lines.unitPrice", UiText.T("Line {0}: enter a unit price of zero or more.", line.LineNumber));
                return;
            }

            if (unitPrice != line.OriginalUnitPrice)
            {
                edit["unitPrice"] = new
                {
                    amount = unitPrice.ToString("0.0000", CultureInfo.InvariantCulture),
                    currency = Order.Currency,
                };
            }

            if (!DateOnly.TryParseExact(line.PromisedDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var promisedDate))
            {
                _formProblem = Missing("lines.promisedDate", UiText.T("Line {0}: enter the promised date as yyyy-MM-dd.", line.LineNumber));
                return;
            }

            if (promisedDate != line.OriginalPromisedDate)
            {
                edit["promisedDate"] = promisedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            if (edit.Count == 0)
            {
                continue;
            }

            edit["purchaseOrderLineId"] = line.PurchaseOrderLineId;
            changed.Add(edit);
        }

        if (changed.Count == 0)
        {
            _formProblem = Missing("lines", UiText.T("Change at least one line quantity, unit price, or promised date."));
            return;
        }

        _amendBusy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{Order.Id}/amend",
            new { reason = _amendReason.Trim(), lines = changed },
            ifMatch: Order.Version);

        _amendBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _amending = false;
        var message = result.Value.Status == "pending_approval"
            ? UiText.T("Purchase order {0} amended to version {1} and awaits re-approval.", result.Value.DocumentNumber, result.Value.Version)
            : UiText.T("Purchase order {0} amended to version {1}.", result.Value.DocumentNumber, result.Value.Version);
        await OnUpdated.InvokeAsync(message);
    }

    private void BeginWaive()
    {
        _actionProblem = null;
        _formProblem = null;
        _waiveReason = "";
        _waiveLines = Order.Lines
            .Where(line => line.RemainingQuantity.Amount > 0)
            .OrderBy(line => line.LineNumber)
            .Select(line => new WaiveLineDraft
            {
                PurchaseOrderLineId = line.Id,
                LineNumber = line.LineNumber,
                ItemId = line.ItemId,
                Uom = line.Uom,
                Remaining = line.RemainingQuantity.Amount,
                WaivedQuantity = line.RemainingQuantity.Amount.ToString("0.000000", CultureInfo.InvariantCulture),
            })
            .ToList();
        _waiving = true;
    }

    private void CancelWaive()
    {
        _waiving = false;
        _waiveLines = [];
        _waiveReason = "";
        _formProblem = null;
    }

    private async Task ConfirmWaiveAsync()
    {
        _formProblem = null;

        if (string.IsNullOrWhiteSpace(_waiveReason))
        {
            _formProblem = Missing("reason", UiText.T("Enter the reason for waiving the remaining quantity."));
            return;
        }

        var waived = new List<object>();

        foreach (var line in _waiveLines)
        {
            if (!decimal.TryParse(line.WaivedQuantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity < 0)
            {
                _formProblem = Missing("lines.waivedQuantity", UiText.T("Line {0}: enter a waived quantity of zero or more.", line.LineNumber));
                return;
            }

            if (quantity > line.Remaining)
            {
                _formProblem = Missing("lines.waivedQuantity", UiText.T("Line {0}: the waived quantity exceeds the remaining quantity.", line.LineNumber));
                return;
            }

            if (quantity == 0)
            {
                continue;
            }

            waived.Add(new
            {
                purchaseOrderLineId = line.PurchaseOrderLineId,
                waivedQuantity = new
                {
                    value = quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    uom = line.Uom,
                },
            });
        }

        if (waived.Count == 0)
        {
            _formProblem = Missing("lines.waivedQuantity", UiText.T("Enter a waived quantity greater than zero on at least one line."));
            return;
        }

        _waiveBusy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{Order.Id}/waive",
            new { reason = _waiveReason.Trim(), lines = waived },
            ifMatch: Order.Version);

        _waiveBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _waiving = false;
        await OnUpdated.InvokeAsync(UiText.T("Purchase order {0} waived quantities updated.", result.Value.DocumentNumber));
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string LineLabel(Guid purchaseOrderLineId) =>
        Order.Lines.FirstOrDefault(x => x.Id == purchaseOrderLineId) is { } line
            ? UiText.T("Line {0} · {1}", line.LineNumber, ItemLabel(line.ItemId))
            : ShortId(purchaseOrderLineId);

    private string ActorLabel(Guid? actorUserId) =>
        actorUserId is null
            ? UiText.T("Unknown")
            : actorUserId == Session.UserId
                ? UiText.T("You")
                : ShortId(actorUserId);

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private sealed class AmendLineDraft
    {
        public Guid PurchaseOrderLineId { get; set; }

        public int LineNumber { get; set; }

        public Guid ItemId { get; set; }

        public string Uom { get; set; } = "";

        public decimal OriginalQuantity { get; set; }

        public decimal OriginalUnitPrice { get; set; }

        public DateOnly OriginalPromisedDate { get; set; }

        public string Quantity { get; set; } = "";

        public string UnitPrice { get; set; } = "";

        public string PromisedDate { get; set; } = "";
    }

    private sealed class ReviseLineDraft
    {
        public Guid? ItemId { get; set; }

        public Guid? OriginalItemId { get; set; }

        public string Uom { get; set; } = "";

        public string Quantity { get; set; } = "";

        public string UnitPrice { get; set; } = "";

        public string TaxCode { get; set; } = "";

        public string PromisedDate { get; set; } = "";
    }

    private sealed class WaiveLineDraft
    {
        public Guid PurchaseOrderLineId { get; set; }

        public int LineNumber { get; set; }

        public Guid ItemId { get; set; }

        public string Uom { get; set; } = "";

        public decimal Remaining { get; set; }

        public string WaivedQuantity { get; set; } = "";
    }
}
