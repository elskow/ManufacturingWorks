using Blazicons;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Requisitions;

public partial class RequisitionsPanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter] public Guid? RequisitionPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _busy;
    private PurchaseRequisition? _rejecting;
    private string _rejectReason = "";
    private ApiProblem? _rejectProblem;
    private bool _rejectBusy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<Department> _departments = [];
    private List<LegalEntity> _entities = [];
    private List<Item> _items = [];
    private List<Membership> _memberships = [];
    private List<PurchaseOrder> _orders = [];
    private List<GoodsReceipt> _goodsReceipts = [];
    private List<PurchaseRequisition> _requisitions = [];

    private PurchaseRequisition? _selectedRequisition;
    private Guid? _appliedRequisitionDetailPreselect;
    private string _requisitionFilter = "";
    private string? _requisitionStatusFilter;
    private string _requisitionSort = "action";
    private bool _requisitionSortDescending;

    private bool _canRequisitionManage => Session.HasPermission("procurement.requisition.manage");

    private bool _canRequisitionApprove => Session.HasPermission("procurement.requisition.approve");

    private bool _canOrderManage => Session.HasPermission("procurement.order.manage");

    private bool _loaded;

    private string EntityCurrency =>
        _entities.FirstOrDefault(x => x.Id == EntityId)?.BaseCurrency ?? "";

    private IEnumerable<Department> DepartmentsForEntity =>
        _departments.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code);

    protected override async Task OnInitializedAsync()
    {
        var departments = await Api.GetAllAsync<Department>("departments");
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");
        var items = await Api.GetAllAsync<Item>("items");
        var memberships = await Api.GetAllAsync<Membership>("memberships");

        if (departments.Ok && departments.Value is not null)
        {
            _departments = departments.Value;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        _items = items.Value;
        _entities = entities.Value ?? [];
        _memberships = memberships.Value ?? [];
        await LoadAsync();
    }

    protected override Task OnParametersSetAsync()
    {
        ApplyRequisitionPreselect();
        return Task.CompletedTask;
    }

    private async Task LoadAsync()
    {
        var entityId = EntityId;
        _pageProblem = null;
        _selectedRequisition = null;
        _requisitions = [];
        _orders = [];
        _goodsReceipts = [];

        var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");
        var receipts = await Api.GetAllAsync<GoodsReceipt>($"goods-receipts?legalEntityId={entityId}");
        var requisitions = await Api.GetAllAsync<PurchaseRequisition>($"purchase-requisitions?legalEntityId={entityId}");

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

        if (!receipts.Ok || receipts.Value is null)
        {
            _pageProblem = receipts.Problem;
            return;
        }

        _requisitions = requisitions.Value;
        _orders = orders.Value;
        _goodsReceipts = receipts.Value;
        _loaded = true;
    }

    private bool HasPurchaseOrder(PurchaseRequisition requisition) =>
        _orders.Any(order => order.Source.DocumentId == requisition.Id && order.Status != "cancelled");

    private void ApplyRequisitionPreselect()
    {
        if (RequisitionPreselect is not { } requisitionId || _appliedRequisitionDetailPreselect == requisitionId)
        {
            return;
        }

        var detail = _requisitions.FirstOrDefault(x => x.Id == requisitionId);

        if (detail is null)
        {
            return;
        }

        _appliedRequisitionDetailPreselect = requisitionId;
        _selectedRequisition = detail;
    }

    private void SelectRequisition(PurchaseRequisition requisition) =>
        _selectedRequisition = _selectedRequisition?.Id == requisition.Id ? null : requisition;

    private async Task ApproveRequisitionAsync(PurchaseRequisition requisition)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PurchaseRequisition>(
            $"purchase-requisitions/{requisition.Id}/approve",
            new { decision = "approved" },
            idempotencyKey: NewKey("requisition_approve"),
            ifMatch: requisition.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Requisition {result.Value.DocumentNumber} approved.";
        await LoadAsync();
        _selectedRequisition = _requisitions.FirstOrDefault(x => x.Id == requisition.Id);
    }

    private void BeginReject(PurchaseRequisition requisition)
    {
        _rejecting = requisition;
        _rejectReason = "";
        _rejectProblem = null;
    }

    private void CancelReject()
    {
        _rejecting = null;
        _rejectReason = "";
        _rejectProblem = null;
    }

    private async Task ConfirmRejectAsync()
    {
        if (_rejecting is not { } requisition || string.IsNullOrWhiteSpace(_rejectReason))
        {
            return;
        }

        _rejectBusy = true;
        _rejectProblem = null;

        var result = await Api.PostAsync<PurchaseRequisition>(
            $"purchase-requisitions/{requisition.Id}/approve",
            new { decision = "rejected", reason = _rejectReason.Trim() },
            idempotencyKey: NewKey("requisition_reject"),
            ifMatch: requisition.Version);

        _rejectBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _rejectProblem = result.Problem;
            return;
        }

        _success = $"Requisition {result.Value.DocumentNumber} returned.";
        CancelReject();
        await LoadAsync();
    }

    private async Task RequisitionCreatedAsync(PurchaseRequisition requisition)
    {
        _success = $"Requisition {requisition.DocumentNumber} created.";
        await LoadAsync();
        _selectedRequisition = _requisitions.FirstOrDefault(x => x.Id == requisition.Id);
    }

    private async Task ResubmitRequisitionAsync(PurchaseRequisition requisition)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PurchaseRequisition>(
            $"purchase-requisitions/{requisition.Id}/submit",
            ifMatch: requisition.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Requisition {result.Value.DocumentNumber} resubmitted for approval.";
        await LoadAsync();
        _selectedRequisition = _requisitions.FirstOrDefault(x => x.Id == requisition.Id);
    }

    private List<(string Status, int Count)> RequisitionStatusGroups =>
        _requisitions.GroupBy(requisition => requisition.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<PurchaseRequisition> FilteredRequisitions
    {
        get
        {
            var scoped = _requisitionStatusFilter is { } status
                ? _requisitions.Where(requisition => requisition.Status == status)
                : _requisitions;
            var query = _requisitionFilter.Trim();
            var requisitions = query.Length == 0
                ? scoped
                : scoped.Where(requisition => MatchesRequisition(requisition, query));
            return SortRequisitions(requisitions);
        }
    }

    private void ClearRequisitionFilters()
    {
        _requisitionFilter = "";
        _requisitionStatusFilter = null;
    }

    private void SortRequisitionsBy(string field)
    {
        if (_requisitionSort == field)
        {
            _requisitionSortDescending = !_requisitionSortDescending;
        }
        else
        {
            _requisitionSort = field;
            _requisitionSortDescending = field == "total";
        }
    }

    private List<PurchaseRequisition> SortRequisitions(IEnumerable<PurchaseRequisition> requisitions)
    {
        if (_requisitionSort == "action")
        {
            return requisitions
                .OrderBy(requisition => requisition.Status == "submitted" ? 0 : 1)
                .ThenBy(requisition => requisition.RequiredDate)
                .ThenBy(requisition => requisition.DocumentNumber, StringComparer.Ordinal)
                .ToList();
        }

        Func<PurchaseRequisition, IComparable> key = _requisitionSort switch
        {
            "required" => requisition => requisition.RequiredDate,
            "status" => requisition => requisition.Status,
            "total" => requisition => requisition.EstimatedTotal.AmountValue,
            _ => requisition => requisition.DocumentNumber,
        };

        return _requisitionSortDescending
            ? requisitions.OrderByDescending(key).ToList()
            : requisitions.OrderBy(key).ToList();
    }

    private bool MatchesRequisition(PurchaseRequisition requisition, string query) =>
        requisition.DocumentNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || DepartmentLabel(requisition.DepartmentId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(requisition.Status).Contains(query, StringComparison.OrdinalIgnoreCase)
        || requisition.RequiredDate.ToString("yyyy-MM-dd").Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Money(requisition.EstimatedTotal).Contains(query, StringComparison.OrdinalIgnoreCase);

    private string DepartmentLabel(Guid departmentId) =>
        _departments.FirstOrDefault(department => department.Id == departmentId)?.Name
        ?? _departments.FirstOrDefault(department => department.Id == departmentId)?.Code
        ?? "No department";

    private string RequestedByLabel(Guid userId) =>
        userId == Session.UserId
            ? "You"
            : _memberships.FirstOrDefault(membership => membership.UserId == userId)?.Email
            ?? "Another user";

    private bool CanApproveRequisition(PurchaseRequisition requisition) =>
        _canRequisitionApprove
        && requisition.Status == "submitted"
        && requisition.RequesterId != Session.UserId;

    private bool RequisitionAwaitsAnotherApprover(PurchaseRequisition requisition) =>
        _canRequisitionApprove
        && requisition.Status == "submitted"
        && requisition.RequesterId == Session.UserId;

    private static (decimal Total, string Currency) RequisitionTotals(IReadOnlyList<PurchaseRequisition> requisitions) =>
        (
            requisitions.Sum(requisition => requisition.EstimatedTotal.AmountValue),
            requisitions.FirstOrDefault()?.EstimatedTotal.Currency ?? ""
        );

    private PurchaseOrder? LinkedPurchaseOrderFor(PurchaseRequisition requisition) =>
        _orders.FirstOrDefault(x => x.Source.DocumentId == requisition.Id && x.Status != "cancelled");

    private IReadOnlyList<DocumentFlow.Step> RequisitionFlow(PurchaseRequisition requisition)
    {
        var steps = new List<DocumentFlow.Step>
        {
            new("Requisition", requisition.DocumentNumber, Lucide.Clipboard, requisition.Status, RequisitionHref(requisition), Current: true)
        };

        var order = LinkedPurchaseOrderFor(requisition);

        if (order is null)
        {
            AddEmptyProcurementTail(steps);
            return steps;
        }

        steps.Add(new("Purchase order", order.DocumentNumber, Lucide.ShoppingCart, order.Status, PurchaseOrderHref(order)));
        AddReceiptAndInvoice(steps, order);
        return steps;
    }

    private void AddReceiptAndInvoice(List<DocumentFlow.Step> steps, PurchaseOrder order)
    {
        var receipt = _goodsReceipts
            .Where(x => x.PurchaseOrderId == order.Id)
            .OrderByDescending(x => x.ReceivedAt)
            .FirstOrDefault();

        if (receipt is null)
        {
            steps.Add(new("Receipt", "Not received", Lucide.Inbox, Muted: true));
        }
        else
        {
            steps.Add(new("Receipt", receipt.Number, Lucide.Inbox, "received", Href: ReceiptHref(receipt)));
        }

        steps.Add(new("Supplier invoice", "Payables", Lucide.Receipt, Href: "/accounting/supplier-invoices"));
    }

    private static void AddEmptyProcurementTail(List<DocumentFlow.Step> steps)
    {
        steps.Add(new("Purchase order", "Not created", Lucide.ShoppingCart, Muted: true));
        steps.Add(new("Receipt", "Not received", Lucide.Inbox, Muted: true));
        steps.Add(new("Supplier invoice", "Not recorded", Lucide.Receipt, Muted: true));
    }

    private string RequisitionHref(PurchaseRequisition requisition) => RequisitionHref(requisition.LegalEntityId, requisition.Id);

    private static string RequisitionHref(Guid legalEntityId, Guid requisitionId) =>
        $"/procurement/requisitions?entity={legalEntityId}&requisition={requisitionId}";

    private static string PurchaseOrderHref(PurchaseOrder order) =>
        $"/procurement/orders?entity={order.LegalEntityId}&order={order.Id}";

    private static string ReceiptHref(GoodsReceipt receipt) =>
        $"/procurement/receipts?entity={receipt.LegalEntityId}&receipt={receipt.Id}";

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";
}
