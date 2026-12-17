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

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private MatchResult? _matchResult;
    private ApiProblem? _problem;
    private bool _matchBusy;
    private Guid? _orderId;

    private bool _canReceiptPost => Session.HasPermission("procurement.receipt.post");
    private bool _canOrderApprove => Session.HasPermission("procurement.order.approve");
    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");
    private bool _canLedgerPost => Session.HasPermission("accounting.ledger.post");

    protected override void OnParametersSet()
    {
        if (_orderId == Order.Id)
        {
            return;
        }

        _orderId = Order.Id;
        _matchResult = null;
        _problem = null;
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

    private decimal InvoiceableSubtotal(PurchaseOrder order) =>
        order.Lines.Sum(line => Math.Max(0m, line.ReceivedQuantity.Amount - line.InvoicedQuantity.Amount) * line.UnitPrice.AmountValue);

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? "None" : id.Value.ToString()[..8];
}
