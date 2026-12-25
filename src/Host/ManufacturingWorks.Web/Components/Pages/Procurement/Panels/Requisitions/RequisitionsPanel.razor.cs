using Blazicons;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Requisitions;

public partial class RequisitionsPanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter] public Guid? RequisitionPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private bool _busy;
    private PurchaseRequisition? _rejecting;
    private string _rejectReason = "";
    private ApiProblem? _rejectProblem;
    private bool _rejectBusy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private PurchaseRequisition? _revising;
    private Guid? _reviseDepartmentId;
    private string _reviseRequiredDate = "";
    private string _revisePeggedDemandRef = "";
    private List<ReviseLineDraft> _reviseLines = [];
    private ApiProblem? _reviseProblem;
    private bool _reviseBusy;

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

    private bool CanRequisitionManage => Session.HasPermission("procurement.requisition.manage");

    private bool CanRequisitionApprove => Session.HasPermission("procurement.requisition.approve");

    private bool CanOrderManage => Session.HasPermission("procurement.order.manage");

    private bool _loaded;

    private string EntityCurrency =>
        _entities.FirstOrDefault(x => x.Id == EntityId)?.BaseCurrency ?? "";

    private IEnumerable<Department> DepartmentsForEntity =>
        _departments.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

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

    private bool CanReviseRequisition(PurchaseRequisition requisition) =>
        CanRequisitionManage && requisition.Status is "draft" or "rejected";

    private bool CanCancelRequisition(PurchaseRequisition requisition) =>
        CanRequisitionManage && requisition.Status is "draft" or "rejected";

    private void BeginRevise(PurchaseRequisition requisition)
    {
        _revising = requisition;
        _reviseProblem = null;
        _reviseDepartmentId = requisition.DepartmentId;
        _reviseRequiredDate = requisition.RequiredDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _revisePeggedDemandRef = requisition.PeggedDemandRef ?? "";
        _reviseLines = requisition.Lines
            .OrderBy(line => line.LineNumber)
            .Select(line => new ReviseLineDraft
            {
                ItemId = line.ItemId,
                Quantity = line.Quantity.Amount.ToString("0.000000", CultureInfo.InvariantCulture),
                EstimatedUnitPrice = line.EstimatedUnitPrice.AmountValue.ToString("0.0000", CultureInfo.InvariantCulture),
                NeedDate = line.NeedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                PeggedDemandRef = line.PeggedDemandRef ?? ""
            })
            .ToList();

        if (_reviseLines.Count == 0)
        {
            _reviseLines.Add(new ReviseLineDraft { NeedDate = _reviseRequiredDate });
        }
    }

    private void CancelRevise()
    {
        if (_reviseBusy)
        {
            return;
        }

        _revising = null;
        _reviseLines = [];
        _reviseProblem = null;
    }

    private void AddReviseLine() =>
        _reviseLines.Add(new ReviseLineDraft { NeedDate = _reviseRequiredDate });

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
        _reviseProblem = null;

        if (_revising is not { } requisition)
        {
            return;
        }

        if (!DateOnly.TryParse(_reviseRequiredDate, CultureInfo.InvariantCulture, out _))
        {
            _reviseProblem = Missing("requiredDate", UiText.T("Enter a required date."));
            return;
        }

        if (_reviseLines.Count == 0)
        {
            _reviseProblem = Missing("lines", UiText.T("Add at least one line."));
            return;
        }

        var lines = new List<Dictionary<string, object?>>();

        foreach (var draft in _reviseLines)
        {
            if (draft.ItemId is not { } itemId)
            {
                _reviseProblem = Missing("lines.itemId", UiText.T("Choose an item on every line."));
                return;
            }

            if (!TryQuantity(draft.Quantity, out var quantity))
            {
                _reviseProblem = Missing("lines.quantity", UiText.T("Enter a quantity greater than zero on every line."));
                return;
            }

            var item = _items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _reviseProblem = Missing("lines.itemId", UiText.T("An item is no longer in this list."));
                return;
            }

            if (!DateOnly.TryParse(draft.NeedDate, CultureInfo.InvariantCulture, out _))
            {
                _reviseProblem = Missing("lines.needDate", UiText.T("Enter a need date on every line."));
                return;
            }

            object? estimatedPrice = null;

            if (!string.IsNullOrWhiteSpace(draft.EstimatedUnitPrice))
            {
                if (EntityCurrency.Length != 3
                    || !decimal.TryParse(draft.EstimatedUnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price)
                    || price < 0)
                {
                    _reviseProblem = Missing("lines.estimatedUnitPrice", UiText.T("Enter an estimated unit price of zero or more."));
                    return;
                }

                estimatedPrice = new
                {
                    amount = price.ToString("0.0000", CultureInfo.InvariantCulture),
                    currency = EntityCurrency
                };
            }

            var line = new Dictionary<string, object?>
            {
                ["itemId"] = itemId,
                ["quantity"] = new { value = quantity, uom = item.BaseUom },
                ["needDate"] = draft.NeedDate,
                ["peggedDemandRef"] = string.IsNullOrWhiteSpace(draft.PeggedDemandRef) ? null : draft.PeggedDemandRef.Trim()
            };

            if (estimatedPrice is not null)
            {
                line["estimatedUnitPrice"] = estimatedPrice;
            }

            lines.Add(line);
        }

        _reviseBusy = true;

        var result = await Api.PutAsync<PurchaseRequisition>(
            $"purchase-requisitions/{requisition.Id}",
            new
            {
                legalEntityId = requisition.LegalEntityId,
                departmentId = _reviseDepartmentId,
                requiredDate = _reviseRequiredDate,
                peggedDemandRef = string.IsNullOrWhiteSpace(_revisePeggedDemandRef) ? null : _revisePeggedDemandRef.Trim(),
                lines
            },
            ifMatch: requisition.Version);

        _reviseBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _reviseProblem = result.Problem;
            return;
        }

        _revising = null;
        _success = UiText.T("Requisition {0} revised to draft.", result.Value.DocumentNumber);
        await LoadAsync();
        _selectedRequisition = _requisitions.FirstOrDefault(x => x.Id == requisition.Id);
    }

    private async Task CancelRequisitionAsync(PurchaseRequisition requisition)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PurchaseRequisition>(
            $"purchase-requisitions/{requisition.Id}/cancel",
            ifMatch: requisition.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Requisition {0} cancelled.", result.Value.DocumentNumber);
        await LoadAsync();
    }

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

        _success = UiText.T("Requisition {0} approved.", result.Value.DocumentNumber);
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

        _success = UiText.T("Requisition {0} rejected.", result.Value.DocumentNumber);
        CancelReject();
        await LoadAsync();
    }

    private async Task RequisitionCreatedAsync(PurchaseRequisition requisition)
    {
        _success = UiText.T("Requisition {0} created.", requisition.DocumentNumber);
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

        _success = UiText.T("Requisition {0} resubmitted for approval.", result.Value.DocumentNumber);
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
            _ => requisition => requisition.DocumentNumber
        };

        return _requisitionSortDescending
            ? requisitions.OrderByDescending(key).ToList()
            : requisitions.OrderBy(key).ToList();
    }

    private bool MatchesRequisition(PurchaseRequisition requisition, string query) =>
        requisition.DocumentNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || DepartmentLabel(requisition.DepartmentId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(requisition.Status).Contains(query, StringComparison.OrdinalIgnoreCase)
        || requisition.RequiredDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Money(requisition.EstimatedTotal).Contains(query, StringComparison.OrdinalIgnoreCase);

    private string DepartmentLabel(Guid? departmentId) =>
        departmentId is { } id
            ? _departments.FirstOrDefault(department => department.Id == id)?.Name
                ?? _departments.FirstOrDefault(department => department.Id == id)?.Code
                ?? UiText.T("No department")
            : UiText.T("No department");

    private string RequestedByLabel(Guid userId) =>
        userId == Session.UserId
            ? UiText.T("You")
            : _memberships.FirstOrDefault(membership => membership.UserId == userId)?.Email
            ?? UiText.T("Another user");

    private bool CanApproveRequisition(PurchaseRequisition requisition) =>
        CanRequisitionApprove
        && requisition.Status == "submitted"
        && requisition.RequesterId != Session.UserId;

    private bool RequisitionAwaitsAnotherApprover(PurchaseRequisition requisition) =>
        CanRequisitionApprove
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
            new(UiText.T("Requisition"), requisition.DocumentNumber, Lucide.Clipboard, requisition.Status, RequisitionHref(requisition), Current: true)
        };

        var order = LinkedPurchaseOrderFor(requisition);

        if (order is null)
        {
            AddEmptyProcurementTail(steps);
            return steps;
        }

        steps.Add(new(UiText.T("Purchase order"), order.DocumentNumber, Lucide.ShoppingCart, order.Status, PurchaseOrderHref(order)));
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
            steps.Add(new(UiText.T("Receipt"), UiText.T("Not received"), Lucide.Inbox, Muted: true));
        }
        else
        {
            steps.Add(new(UiText.T("Receipt"), receipt.Number, Lucide.Inbox, "received", Href: ReceiptHref(receipt)));
        }

        steps.Add(new(UiText.T("Supplier invoice"), UiText.T("Payables"), Lucide.Receipt, Href: "/accounting/supplier-invoices"));
    }

    private static void AddEmptyProcurementTail(List<DocumentFlow.Step> steps)
    {
        steps.Add(new(UiText.T("Purchase order"), UiText.T("Not created"), Lucide.ShoppingCart, Muted: true));
        steps.Add(new(UiText.T("Receipt"), UiText.T("Not received"), Lucide.Inbox, Muted: true));
        steps.Add(new(UiText.T("Supplier invoice"), UiText.T("Not recorded"), Lucide.Receipt, Muted: true));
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

    private static bool TryQuantity(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private sealed class ReviseLineDraft
    {
        public Guid? ItemId { get; set; }

        public string Quantity { get; set; } = "";

        public string EstimatedUnitPrice { get; set; } = "";

        public string NeedDate { get; set; } = "";

        public string PeggedDemandRef { get; set; } = "";
    }
}
