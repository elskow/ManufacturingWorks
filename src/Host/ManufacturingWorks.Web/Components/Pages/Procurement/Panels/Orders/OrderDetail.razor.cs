using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Orders;

public partial class OrderDetail
{
    [Parameter, EditorRequired] public PurchaseOrder Order { get; set; } = default!;

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<DocumentFlow.Step> Flow { get; set; } = [];

    [Parameter, EditorRequired] public string Supplier { get; set; } = "";

    [Parameter, EditorRequired] public string RaisedBy { get; set; } = "";

    [Parameter] public bool CanIssue { get; set; }

    [Parameter] public bool AwaitsApprover { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback OnPrevious { get; set; }

    [Parameter] public EventCallback OnNext { get; set; }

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

    private MatchResult? _matchResult;
    private ApiProblem? _problem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _formProblem;
    private bool _matchBusy;
    private bool _actionBusy;
    private Guid? _orderId;
    private int _orderVersion;
    private bool _keepMatchOnNextVersion;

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

    private Guid? _overrideLineId;
    private string _overrideReason = "";
    private bool _overrideBusy;

    private bool _canReceiptPost => Session.HasPermission("procurement.receipt.post");
    private bool _canOrderManage => Session.HasPermission("procurement.order.manage");
    private bool _canOrderApprove => Session.HasPermission("procurement.order.approve");
    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");
    private bool _canLedgerPost => Session.HasPermission("accounting.ledger.post");
    private bool _canOverrideMatch =>
        Session.HasPermission("procurement.match.override")
        || Session.HasPermission("accounting.invoice.match.override");

    protected override void OnParametersSet()
    {
        if (_orderId == Order.Id)
        {
            if (_orderVersion != Order.Version)
            {
                _orderVersion = Order.Version;

                if (_keepMatchOnNextVersion)
                {
                    _keepMatchOnNextVersion = false;
                }
                else
                {
                    _matchResult = null;
                    _overrideLineId = null;
                }
            }

            return;
        }

        _orderId = Order.Id;
        _orderVersion = Order.Version;
        _keepMatchOnNextVersion = false;
        _matchResult = null;
        _problem = null;
        _actionProblem = null;
        _formProblem = null;
        _rejecting = false;
        _amending = false;
        _waiving = false;
        _overrideLineId = null;
    }

    private Task Close()
    {
        _matchResult = null;
        return OnClose.InvokeAsync();
    }

    private async Task LoadMatchResultAsync()
    {
        _problem = null;
        _matchResult = null;
        _matchBusy = true;

        var result = await Api.GetAsync<MatchResult>($"purchase-orders/{Order.Id}/match-result");

        _matchBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _matchResult = result.Value;
    }

    private bool CanReceiveAll(PurchaseOrder order) =>
        _canReceiptPost
        && order.Status is "approved" or "issued" or "partially_received"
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
        _canOrderApprove && order.Status is "approved" or "issued" or "partially_received";

    private bool CanWaive(PurchaseOrder order) =>
        _canOrderApprove
        && order.Status == "partially_received"
        && order.Lines.Any(line => line.RemainingQuantity.Amount > 0);

    private bool CanCancel(PurchaseOrder order) =>
        _canOrderManage
        && order.Status is "draft" or "submitted" or "approved" or "issued" or "partially_received"
        && (order.Lines.All(line => line.ReceivedQuantity.Amount == 0) || _canOrderApprove);

    private bool CanCloseOrder(PurchaseOrder order) =>
        _canOrderApprove
        && order.Status is "partially_received" or "fully_received"
        && order.Lines.All(line => line.RemainingQuantity.Amount == 0);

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

        await OnUpdated.InvokeAsync($"Purchase order {result.Value.DocumentNumber} submitted for approval.");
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

        await OnUpdated.InvokeAsync($"Purchase order {result.Value.DocumentNumber} cancelled.");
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
            _formProblem = Missing("reason", "Enter the reason for rejecting the order.");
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
        await OnUpdated.InvokeAsync($"Purchase order {result.Value.DocumentNumber} returned to draft.");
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
            _formProblem = Missing("reason", "Enter the reason for the amendment.");
            return;
        }

        var changed = new List<object>();

        foreach (var line in _amendLines)
        {
            var edit = new Dictionary<string, object>();

            if (!decimal.TryParse(line.Quantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0)
            {
                _formProblem = Missing("lines.orderedQuantity", $"Line {line.LineNumber}: enter an ordered quantity greater than zero.");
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
                _formProblem = Missing("lines.unitPrice", $"Line {line.LineNumber}: enter a unit price of zero or more.");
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
                _formProblem = Missing("lines.promisedDate", $"Line {line.LineNumber}: enter the promised date as yyyy-MM-dd.");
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
            _formProblem = Missing("lines", "Change at least one line quantity, unit price, or promised date.");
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
            ? $"Purchase order {result.Value.DocumentNumber} amended to version {result.Value.Version} and awaits re-approval."
            : $"Purchase order {result.Value.DocumentNumber} amended to version {result.Value.Version}.";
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
            _formProblem = Missing("reason", "Enter the reason for waiving the remaining quantity.");
            return;
        }

        var waived = new List<object>();

        foreach (var line in _waiveLines)
        {
            if (!decimal.TryParse(line.WaivedQuantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity < 0)
            {
                _formProblem = Missing("lines.waivedQuantity", $"Line {line.LineNumber}: enter a waived quantity of zero or more.");
                return;
            }

            if (quantity > line.Remaining)
            {
                _formProblem = Missing("lines.waivedQuantity", $"Line {line.LineNumber}: the waived quantity exceeds the remaining quantity.");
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
            _formProblem = Missing("lines.waivedQuantity", "Enter a waived quantity greater than zero on at least one line.");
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
        await OnUpdated.InvokeAsync($"Purchase order {result.Value.DocumentNumber} waived quantities updated.");
    }

    private void BeginOverride(Guid purchaseOrderLineId)
    {
        _formProblem = null;
        _overrideLineId = purchaseOrderLineId;
        _overrideReason = "";
    }

    private void CancelOverride()
    {
        _overrideLineId = null;
        _overrideReason = "";
        _formProblem = null;
    }

    private async Task ConfirmOverrideAsync()
    {
        if (_overrideLineId is not { } lineId)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_overrideReason))
        {
            _formProblem = Missing("reason", "Enter the reason for clearing the match exception.");
            return;
        }

        _overrideBusy = true;
        _formProblem = null;

        var result = await Api.PostAsync<MatchResult>(
            $"purchase-orders/{Order.Id}/match-result/override",
            new
            {
                lines = new[]
                {
                    new
                    {
                        purchaseOrderLineId = lineId,
                        reason = _overrideReason.Trim(),
                    },
                },
            },
            ifMatch: Order.Version);

        _overrideBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _matchResult = result.Value;
        _overrideLineId = null;
        _overrideReason = "";
        _keepMatchOnNextVersion = true;
        await OnUpdated.InvokeAsync($"Match exception cleared for {Order.DocumentNumber}.");
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string LineLabel(Guid purchaseOrderLineId) =>
        Order.Lines.FirstOrDefault(x => x.Id == purchaseOrderLineId) is { } line
            ? $"Line {line.LineNumber} · {ItemLabel(line.ItemId)}"
            : ShortId(purchaseOrderLineId);

    private string ActorLabel(Guid? actorUserId) =>
        actorUserId is null
            ? "Unknown"
            : actorUserId == Session.UserId
                ? "You"
                : ShortId(actorUserId);

    private static string ShortId(Guid? id) =>
        id is null ? "None" : id.Value.ToString()[..8];

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = "Required." });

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
