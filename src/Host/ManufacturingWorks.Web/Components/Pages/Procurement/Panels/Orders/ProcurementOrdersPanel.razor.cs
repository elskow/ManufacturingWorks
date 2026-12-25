using System.Globalization;
using Blazicons;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Orders;

public partial class ProcurementOrdersPanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter] public Guid? OrderPreselect { get; set; }

    [Parameter] public Guid? RequisitionPreselect { get; set; }

    [Parameter] public Guid? QuotationPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private FlowChains Chains { get; set; } = null!;

    private bool _busy;
    private bool _loaded;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<LegalEntity> _entities = [];
    private List<BusinessPartner> _suppliers = [];
    private List<Item> _items = [];
    private List<Membership> _memberships = [];
    private List<PaymentTerms> _terms = [];
    private List<TaxCode> _taxCodes = [];
    private List<PurchaseRequisition> _requisitions = [];
    private List<Rfq> _rfqs = [];
    private List<PurchaseOrder> _orders = [];
    private List<GoodsReceipt> _goodsReceipts = [];

    private PurchaseOrder? _selectedOrder;
    private string _orderFilter = "";
    private string? _orderStatusFilter;
    private string _orderSort = "number";
    private bool _orderSortDescending;
    private Guid? _appliedOrderPreselect;

    private PurchaseOrder? _rejectOrder;
    private string _rejectReason = "";
    private bool _rejectBusy;
    private ApiProblem? _rejectProblem;

    private PurchaseOrder? _chainOrder;
    private ChainPlan? _chainPlan;
    private IReadOnlyList<ChainStepResult> _chainProgress = [];
    private ChainResult? _chainResult;
    private bool _chainBusy;

    private bool CanOrderManage => Session.HasPermission("procurement.order.manage");
    private bool CanOrderApprove => Session.HasPermission("procurement.order.approve");
    private bool CanReceiptPost => Session.HasPermission("procurement.receipt.post");
    private bool CanReturnManage => Session.HasPermission("procurement.return.manage");
    private bool CanManageTerms => Session.HasPermission("masterdata.payment-term.manage");

    private IEnumerable<BusinessPartner> Suppliers =>
        _suppliers.Where(x => x.IsActive && x.IsSupplier).OrderBy(x => x.Code, StringComparer.Ordinal);

    private List<PurchaseRequisition> ApprovedRequisitions =>
        _requisitions.Where(x => x.Status == "approved").OrderByDescending(x => x.RequiredDate).ToList();

    private IEnumerable<(Rfq Rfq, Guid SupplierQuotationId, Guid SupplierId, int LineCount)> ReceivedQuotations =>
        _rfqs
            .SelectMany(rfq => rfq.Quotations
                .Where(quotation => quotation.Status == "received")
                .Select(quotation => (Rfq: rfq, Quotation: quotation)))
            .GroupBy(x => x.Quotation.SupplierQuotationId)
            .Select(group =>
            {
                var first = group.First();
                return (first.Rfq, group.Key, first.Quotation.SupplierId, group.Count());
            })
            .OrderByDescending(x => x.Rfq.CreatedAt);

    private string EntityCurrency =>
        _entities.FirstOrDefault(x => x.Id == EntityId)?.BaseCurrency ?? "";

    protected override async Task OnInitializedAsync()
    {
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");
        var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");
        var items = await Api.GetAllAsync<Item>("items");
        var memberships = await Api.GetAllAsync<Membership>("memberships");
        var terms = CanManageTerms
            ? await Api.GetAllAsync<PaymentTerms>("payment-terms")
            : new ApiResponse<List<PaymentTerms>>(false, 0, null, null);

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        if (!partners.Ok || partners.Value is null)
        {
            _pageProblem = partners.Problem;
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        _entities = entities.Value;
        _suppliers = partners.Value;
        _items = items.Value;
        _memberships = memberships.Value ?? [];

        if (terms.Ok && terms.Value is not null)
        {
            _terms = terms.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
        }

        await LoadAsync();
    }

    protected override Task OnParametersSetAsync()
    {
        ApplyOrderPreselect();
        return Task.CompletedTask;
    }

    private async Task LoadAsync()
    {
        var entityId = EntityId;
        _pageProblem = null;
        _selectedOrder = null;
        _requisitions = [];
        _rfqs = [];
        _orders = [];
        _goodsReceipts = [];

        var requisitions = await Api.GetAllAsync<PurchaseRequisition>($"purchase-requisitions?legalEntityId={entityId}");
        var rfqs = await Api.GetAllAsync<Rfq>($"rfqs?legalEntityId={entityId}");
        var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");
        var receipts = await Api.GetAllAsync<GoodsReceipt>($"goods-receipts?legalEntityId={entityId}");
        var taxCodes = await Api.GetAllAsync<TaxCode>($"tax-codes?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!requisitions.Ok || requisitions.Value is null)
        {
            _pageProblem = requisitions.Problem;
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!rfqs.Ok || rfqs.Value is null)
        {
            _pageProblem = rfqs.Problem;
            return;
        }

        if (!receipts.Ok || receipts.Value is null)
        {
            _pageProblem = receipts.Problem;
            return;
        }

        _requisitions = requisitions.Value;
        _rfqs = rfqs.Value.OrderByDescending(x => x.CreatedAt).ToList();
        _orders = orders.Value;
        _goodsReceipts = receipts.Value;
        _taxCodes = taxCodes.Ok && taxCodes.Value is not null ? taxCodes.Value : [];
        _loaded = true;
    }

    private void ApplyOrderPreselect()
    {
        if (OrderPreselect is not { } orderId || _appliedOrderPreselect == orderId)
        {
            return;
        }

        var order = _orders.FirstOrDefault(x => x.Id == orderId);

        if (order is null)
        {
            return;
        }

        _appliedOrderPreselect = orderId;
        _selectedOrder = order;
    }

    private void SelectOrder(PurchaseOrder order) =>
        _selectedOrder = _selectedOrder?.Id == order.Id ? null : order;

    private void CloseOrderDetail() => _selectedOrder = null;

    private async Task SubmitOrderAsync(PurchaseOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{order.Id}/submit",
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Value.Status == "pending_approval"
            ? UiText.T("Purchase order {0} submitted and awaiting approval.", result.Value.DocumentNumber)
            : UiText.T("Purchase order {0} submitted and approved.", result.Value.DocumentNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task ApproveOrderAsync(PurchaseOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{order.Id}/approve",
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Purchase order {0} approved.", result.Value.DocumentNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private void BeginReject(PurchaseOrder order)
    {
        _rejectOrder = order;
        _rejectReason = "";
        _rejectProblem = null;
    }

    private void CancelReject()
    {
        if (_rejectBusy)
        {
            return;
        }

        _rejectOrder = null;
        _rejectReason = "";
        _rejectProblem = null;
    }

    private async Task ConfirmRejectAsync()
    {
        if (_rejectOrder is not { } order)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_rejectReason))
        {
            _rejectProblem = new ApiProblem("WEB_FIELD_REQUIRED", UiText.T("Enter a reason for rejecting the order."), 400, new Dictionary<string, string> { ["reason"] = UiText.T("Required.") });
            return;
        }

        _rejectBusy = true;
        _rejectProblem = null;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{order.Id}/reject",
            new { reason = _rejectReason.Trim() },
            ifMatch: order.Version);

        _rejectBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _rejectProblem = result.Problem;
            return;
        }

        _rejectOrder = null;
        _rejectReason = "";
        _actionProblem = null;
        _success = UiText.T("Purchase order {0} rejected.", result.Value.DocumentNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task IssueOrderAsync(PurchaseOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{order.Id}/issue",
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Purchase order {0} issued.", result.Value.DocumentNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task CancelOrderAsync(PurchaseOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{order.Id}/cancel",
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Purchase order {0} cancelled.", result.Value.DocumentNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task CloseOrderAsync(PurchaseOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PurchaseOrder>(
            $"purchase-orders/{order.Id}/close",
            idempotencyKey: NewKey("purchase_order_close"),
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Purchase order {0} closed.", result.Value.DocumentNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task OrderCreatedAsync(PurchaseOrder order)
    {
        _success = UiText.T("Purchase order {0} created.", order.DocumentNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task OrderUpdatedAsync(string message)
    {
        var orderId = _selectedOrder?.Id;
        _actionProblem = null;
        _success = message;
        await LoadAsync();
        _selectedOrder = orderId is null ? null : _orders.FirstOrDefault(x => x.Id == orderId.Value);
    }

    private async Task QuotationAwardedAsync(PurchaseOrder order)
    {
        _success = UiText.T("Purchase order {0} created from the quotation.", order.DocumentNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task InvoiceReceivedAsync(PurchaseOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Chains.InvoicePurchaseAsync(order, CancellationToken.None);

        _busy = false;

        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Summary;
    }

    private void OpenReceiveChain(PurchaseOrder order)
    {
        _chainOrder = order;
        _chainPlan = Chains.PlanReceive(order);
        _chainProgress = [];
        _chainResult = null;
    }

    private void CloseChain()
    {
        _chainOrder = null;
        _chainPlan = null;
        _chainProgress = [];
        _chainResult = null;
    }

    private Task ReportChainStepAsync(ChainStepResult step)
    {
        _chainProgress = _chainProgress.Any(result => string.Equals(result.Key, step.Key, StringComparison.Ordinal))
            ? _chainProgress.Select(result => string.Equals(result.Key, step.Key, StringComparison.Ordinal) ? step : result).ToArray()
            : [.. _chainProgress, step];

        return InvokeAsync(StateHasChanged);
    }

    private async Task ConfirmChainAsync()
    {
        if (_chainOrder is not { } order || _chainBusy)
        {
            return;
        }

        _chainBusy = true;
        _chainResult = null;

        try
        {
            var result = await Chains.ReceivePurchaseAsync(order, ReportChainStepAsync, CancellationToken.None);

            if (result.Ok)
            {
                _actionProblem = null;
                _success = result.Summary;
                CloseChain();
                await LoadAsync();
                _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
                return;
            }

            _chainResult = result;
            await LoadAsync();
            _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
        }
        finally
        {
            _chainBusy = false;
        }
    }

    private bool CanSubmitOrder(PurchaseOrder order) =>
        CanOrderManage && order.Status == "draft";

    private bool CanApproveOrder(PurchaseOrder order) =>
        CanOrderApprove
        && order.Status == "pending_approval"
        && order.CreatedBy != Session.UserId;

    private bool CanRejectOrder(PurchaseOrder order) =>
        CanOrderApprove
        && order.Status is "submitted" or "pending_approval"
        && order.CreatedBy != Session.UserId;

    private bool CanIssueOrder(PurchaseOrder order) =>
        CanOrderManage && order.Status == "approved";

    private bool CanReceiveAll(PurchaseOrder order) =>
        CanReceiptPost
        && order.Status is "issued" or "partially_received"
        && order.Lines.Any(line => line.RemainingQuantity.Amount > 0);

    private bool CanCancelOrder(PurchaseOrder order) =>
        CanOrderManage
        && order.Status is "draft" or "rejected" or "submitted" or "pending_approval" or "approved" or "issued" or "partially_received"
        && order.Lines.All(line => line.ReceivedQuantity.Amount == 0)
        && !_goodsReceipts.Any(receipt => receipt.PurchaseOrderId == order.Id);

    private bool CanCloseOrder(PurchaseOrder order) =>
        CanOrderApprove
        && order.Status is "partially_received" or "fully_received"
        && order.Lines.All(line => line.RemainingQuantity.Amount == 0);

    private bool CanReturnOrder(PurchaseOrder order) =>
        CanReturnManage
        && order.Status is "issued" or "partially_received" or "fully_received"
        && order.Lines.Any(line => line.ReceivedQuantity.Amount > 0);

    private static string ReturnHref(PurchaseOrder order) =>
        $"/procurement/returns?entity={order.LegalEntityId}&order={order.Id}";

    private bool OrderAwaitsAnotherApprover(PurchaseOrder order) =>
        CanOrderApprove
        && order.CreatedBy == Session.UserId
        && order.Status is "submitted" or "pending_approval";

    private List<(string Status, int Count)> OrderStatusGroups =>
        _orders.GroupBy(order => order.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<PurchaseOrder> FilteredOrders
    {
        get
        {
            var scoped = _orderStatusFilter is { } status
                ? _orders.Where(order => order.Status == status)
                : _orders;
            var query = _orderFilter.Trim();
            var orders = query.Length == 0
                ? scoped
                : scoped.Where(order => MatchesOrder(order, query));
            return SortOrders(orders);
        }
    }

    private void ClearOrderFilters()
    {
        _orderFilter = "";
        _orderStatusFilter = null;
    }

    private void SortOrdersBy(string field)
    {
        if (_orderSort == field)
        {
            _orderSortDescending = !_orderSortDescending;
        }
        else
        {
            _orderSort = field;
            _orderSortDescending = field is "promised" or "total";
        }
    }

    private List<PurchaseOrder> SortOrders(IEnumerable<PurchaseOrder> orders)
    {
        Func<PurchaseOrder, IComparable> key = _orderSort switch
        {
            "supplier" => order => SupplierLabel(order.SupplierId),
            "status" => order => order.Status,
            "promised" => order => order.PromisedDate,
            "total" => order => order.OrderedTotal.AmountValue,
            _ => order => order.DocumentNumber
        };

        return _orderSortDescending
            ? orders.OrderByDescending(key).ToList()
            : orders.OrderBy(key).ToList();
    }

    private int SelectedOrderIndex =>
        _selectedOrder is null ? -1 : FilteredOrders.FindIndex(order => order.Id == _selectedOrder.Id);

    private string OrderPosition =>
        SelectedOrderIndex is var index && index >= 0
            ? $"{index + 1} / {FilteredOrders.Count}"
            : "";

    private void StepOrder(int delta)
    {
        var orders = FilteredOrders;
        var index = SelectedOrderIndex;

        if (index < 0)
        {
            return;
        }

        var next = Math.Clamp(index + delta, 0, orders.Count - 1);

        if (next != index)
        {
            _selectedOrder = orders[next];
        }
    }

    private bool MatchesOrder(PurchaseOrder order, string query) =>
        order.DocumentNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || SupplierLabel(order.SupplierId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(order.Status).Contains(query, StringComparison.OrdinalIgnoreCase)
        || order.PromisedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Money(order.OrderedTotal).Contains(query, StringComparison.OrdinalIgnoreCase);

    private static (decimal Total, string Currency) OrderTotals(IReadOnlyList<PurchaseOrder> orders) =>
        (
            orders.Sum(order => order.OrderedTotal.AmountValue),
            orders.FirstOrDefault()?.OrderedTotal.Currency ?? ""
        );

    private IReadOnlyList<DocumentFlow.Step> PurchaseOrderFlow(PurchaseOrder order)
    {
        var steps = new List<DocumentFlow.Step>();
        AddPurchaseOrderSourceStep(steps, order);
        steps.Add(new(UiText.T("Purchase order"), order.DocumentNumber, Lucide.ShoppingCart, order.Status, PurchaseOrderHref(order), Current: true));
        AddReceiptAndInvoice(steps, order);
        return steps;
    }

    private void AddPurchaseOrderSourceStep(List<DocumentFlow.Step> steps, PurchaseOrder order)
    {
        if (order.Source is { Type: "purchase_requisition", DocumentId: var documentId } source)
        {
            var requisition = _requisitions.FirstOrDefault(x => x.Id == documentId);
            steps.Add(new(UiText.T("Requisition"), requisition?.DocumentNumber ?? Display.Text(source.DocumentNumber), Lucide.Clipboard, requisition?.Status, RequisitionHref(order.LegalEntityId, documentId)));
        }
        else if (order.Source is { } otherSource)
        {
            steps.Add(new(UiText.T("Source"), Display.Text(otherSource.DocumentNumber), Lucide.FileText, Muted: true));
        }
        else
        {
            steps.Add(new(UiText.T("Source"), UiText.T("Direct order"), Lucide.FileText, Muted: true));
        }
    }

    private void AddReceiptAndInvoice(List<DocumentFlow.Step> steps, PurchaseOrder order)
    {
        var receipt = _goodsReceipts
            .Where(x => x.PurchaseOrderId == order.Id)
            .OrderByDescending(x => x.ReceivedAt)
            .FirstOrDefault();

        if (receipt is null)
        {
            steps.Add(new(UiText.T("Receipt"), UiText.T("Not received"), Lucide.Inbox, Muted: true));
        }
        else
        {
            steps.Add(new(UiText.T("Receipt"), receipt.Number, Lucide.Inbox, "received", Href: ReceiptHref(receipt)));
        }

        steps.Add(new(UiText.T("Supplier invoice"), UiText.T("Payables"), Lucide.Receipt, Href: "/accounting/supplier-invoices"));
    }

    private static string RequisitionHref(Guid legalEntityId, Guid requisitionId) =>
        $"/procurement/requisitions?entity={legalEntityId}&requisition={requisitionId}";

    private static string PurchaseOrderHref(PurchaseOrder order) =>
        $"/procurement/orders?entity={order.LegalEntityId}&order={order.Id}";

    private static string ReceiptHref(GoodsReceipt receipt) =>
        $"/procurement/receipts?entity={receipt.LegalEntityId}&receipt={receipt.Id}";

    private string SupplierLabel(Guid supplierId)
    {
        var supplier = _suppliers.FirstOrDefault(x => x.Id == supplierId);
        return supplier is null ? ShortId(supplierId) : $"{supplier.Code} · {supplier.Name}";
    }

    private string RaisedByLabel(Guid userId) =>
        userId == Session.UserId
            ? UiText.T("You")
            : _memberships.FirstOrDefault(x => x.UserId == userId)?.Email ?? ShortId(userId);

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";
}
