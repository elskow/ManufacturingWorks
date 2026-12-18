using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow : IDisposable
{
    [Parameter] public string? Board { get; set; }

    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    [Inject] private FlowChains Chains { get; set; } = default!;

    private static readonly string[] KnownBoards = ["order-to-cash", "procure-to-pay", "plan-to-produce"];

    private static readonly FlowColumn EndedColumn =
        new("ended", "Ended", "No cancelled or rejected documents.", "ended", []);

    private static readonly FlowColumn[] OrderToCashColumns =
    [
        new("draft", "Draft", "No orders waiting for confirmation.", "draft", ["draft"]),
        new("confirmed", "Confirmed", "No confirmed orders waiting for stock.", "open", ["confirmed"]),
        new("reserved", "Reserved", "No reserved orders waiting for delivery.", "work", ["partially_reserved", "reserved"]),
        new("delivered", "Delivered", "No delivered orders waiting for an invoice.", "done", ["partially_delivered", "delivered"]),
        new("invoiced", "Invoiced", "No invoiced or completed orders yet.", "done", ["partially_invoiced", "invoiced", "completed"])
    ];

    private static readonly string[] SalesEndedStatuses = ["cancelled", "rejected"];

    private static readonly FlowColumn[] ProcureToPayColumns =
    [
        new("draft", "Draft", "No purchase orders in draft.", "draft", ["draft"]),
        new("approval", "In approval", "No purchase orders waiting for approval.", "draft", ["submitted", "pending_approval"]),
        new("approved", "Approved", "No approved orders waiting for issue.", "open", ["approved"]),
        new("issued", "Issued", "No issued orders waiting for goods.", "work", ["issued"]),
        new("receiving", "Receiving", "No orders partly received.", "work", ["partially_received"]),
        new("received", "Received", "No orders fully received.", "done", ["fully_received"]),
        new("closed", "Closed", "No purchase orders closed.", "done", ["closed"])
    ];

    private static readonly string[] ProcurementEndedStatuses = ["cancelled", "rejected"];

    private static readonly FlowColumn[] PlanToProduceColumns =
    [
        new("planned", "Planned", "No production orders waiting for release.", "draft", ["draft", "planned"]),
        new("released", "Released", "No orders waiting to start.", "open", ["released"]),
        new("running", "In progress", "No orders currently running.", "work", ["in_progress", "on_hold"]),
        new("completed", "Completed", "No orders waiting for closing.", "done", ["completed"]),
        new("closed", "Closed", "No production orders closed.", "done", ["closed"])
    ];

    private static readonly string[] ManufacturingEndedStatuses = ["cancelled"];

    private bool _loading = true;
    private bool _accessDenied;
    private string? _loadedBoard;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _referenceProblem;
    private FlowCard? _failedCard;
    private Guid? _entityId;
    private IReadOnlyList<LegalEntity> _entities = [];
    private IReadOnlyList<BusinessPartner> _partners = [];
    private IReadOnlyList<Item> _items = [];
    private List<SalesOrder> _salesOrders = [];
    private List<PurchaseOrder> _purchaseOrders = [];
    private List<ProductionOrder> _productionOrders = [];
    private string _search = "";
    private bool _overdueOnly;
    private bool _showEnded;
    private string? _openMenuKey;
    private FlowCard? _dragCard;
    private string? _hoveredColumn;
    private string? _busyKey;
    private string? _toast;
    private string? _toastHref;
    private CancellationTokenSource? _toastExpiry;
    private FlowDialog? _dialog;
    private string _dialogReason = "";
    private string? _dialogError;
    private SalesOrder? _shipOrder;
    private PurchaseOrder? _receiveOrder;
    private ProductionOrder? _runOrder;
    private FlowCard? _chainCard;
    private ChainPlan? _chainPlan;
    private IReadOnlyList<ChainStepResult> _chainProgress = [];
    private ChainResult? _chainResult;
    private bool _chainBusy;
    private CancellationTokenSource? _chainToken;

    private string CurrentBoard =>
        KnownBoards.FirstOrDefault(candidate => string.Equals(candidate, Board, StringComparison.OrdinalIgnoreCase))
        ?? KnownBoards[0];

    private DateOnly Today
    {
        get
        {
            var zone = _entities.FirstOrDefault(entity => entity.Id == _entityId)?.TimeZone;

            if (string.IsNullOrWhiteSpace(zone))
            {
                return DateOnly.FromDateTime(DateTime.UtcNow);
            }

            try
            {
                return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
            }
            catch (TimeZoneNotFoundException)
            {
                return DateOnly.FromDateTime(DateTime.UtcNow);
            }
            catch (InvalidTimeZoneException)
            {
                return DateOnly.FromDateTime(DateTime.UtcNow);
            }
        }
    }

    private string BoardTitle => CurrentBoard switch
    {
        "procure-to-pay" => "Procure to pay",
        "plan-to-produce" => "Plan to produce",
        _ => "Order to cash"
    };

    private string BoardSubtitle => CurrentBoard switch
    {
        "procure-to-pay" => "Move purchase orders from approval through goods receipt and closing.",
        "plan-to-produce" => "Release, execute, and close shop-floor production orders.",
        _ => "Progress sales orders from confirmation and stock reservation through delivery."
    };

    private string ModuleHref
    {
        get
        {
            var path = CurrentBoard switch
            {
                "procure-to-pay" => "/procurement/orders",
                "plan-to-produce" => "/manufacturing/orders",
                _ => "/sales/orders"
            };

            return _entityId is { } entityId ? $"{path}?entity={entityId}" : path;
        }
    }

    private string ModuleLabel => CurrentBoard switch
    {
        "procure-to-pay" => "Purchase orders",
        "plan-to-produce" => "Production orders",
        _ => "Sales orders"
    };

    private string? ChainProblemHref => _chainResult?.Problem?.Code switch
    {
        "FLOW_QUALITY_HOLD" => _entityId is { } entityId ? $"/quality/inspections?entity={entityId}" : "/quality/inspections",
        null => null,
        _ => ModuleHref
    };

    private IReadOnlyList<FlowColumn> CurrentColumns => CurrentBoard switch
    {
        "procure-to-pay" => ProcureToPayColumns,
        "plan-to-produce" => PlanToProduceColumns,
        _ => OrderToCashColumns
    };

    private IReadOnlyList<string> CurrentEndedStatuses => CurrentBoard switch
    {
        "procure-to-pay" => ProcurementEndedStatuses,
        "plan-to-produce" => ManufacturingEndedStatuses,
        _ => SalesEndedStatuses
    };

    private IReadOnlyList<FlowColumn> VisibleColumns => ShowEndedColumn
        ? [.. CurrentColumns, EndedColumn]
        : CurrentColumns;

    private bool ShowEndedColumn =>
        _showEnded || (_dragCard?.Moves.Any(move => move.ColumnKey == "ended") ?? false);

    private bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(_search) || _overdueOnly;

    private IReadOnlyList<FlowCard> AllCards => CurrentBoard switch
    {
        "procure-to-pay" => _purchaseOrders.Select(PurchaseCard).OrderBy(card => card.SortDate).ToArray(),
        "plan-to-produce" => _productionOrders.Select(ProductionCard).OrderBy(card => card.SortDate).ToArray(),
        _ => _salesOrders.Select(SalesCard).OrderBy(card => card.SortDate).ToArray()
    };

    private IReadOnlyList<FlowCard> Cards
    {
        get
        {
            var query = _search.Trim();

            return AllCards
                .Where(card => ShowEndedColumn || card.StageKey != "ended")
                .Where(card => !_overdueOnly || IsOverdue(card))
                .Where(card => query.Length == 0
                    || card.Number.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || card.Party.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
    }

    private IReadOnlyList<FlowCard> CardsFor(FlowColumn column) =>
        Cards.Where(card => string.Equals(card.StageKey, column.Key, StringComparison.Ordinal)).ToArray();

    private int VisibleCardTotal => AllCards.Count(card => ShowEndedColumn || card.StageKey != "ended");

    private int EndedCount => AllCards.Count(card => card.StageKey == "ended");

    private int OverdueCount => AllCards.Count(IsOverdue);

    private bool IsOverdue(FlowCard card) =>
        card.Tone is not ("done" or "ended") && card.SortDate < Today;

    private static bool ShouldShowStatusTag(FlowColumn column, FlowCard card) =>
        !string.Equals(column.Label, Display.Label(card.Status), StringComparison.OrdinalIgnoreCase);

    private void OpenCard(FlowCard card)
    {
        _openMenuKey = null;
        Nav.NavigateTo(card.OpenHref);
    }

    private void HandleCardKeyDown(KeyboardEventArgs e, FlowCard card)
    {
        if (e.Key == "Enter")
        {
            OpenCard(card);
        }
    }

    private void ToggleCardMenu(string key)
    {
        _openMenuKey = string.Equals(_openMenuKey, key, StringComparison.Ordinal) ? null : key;
    }

    private void CloseCardMenu() => _openMenuKey = null;

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        if (Board is null
            || !KnownBoards.Contains(CurrentBoard, StringComparer.OrdinalIgnoreCase)
            || !string.Equals(Board, CurrentBoard, StringComparison.OrdinalIgnoreCase))
        {
            var target = EntityPreselect is { } preselectedEntity
                ? $"/flow/{CurrentBoard}?entity={preselectedEntity}"
                : $"/flow/{CurrentBoard}";
            Nav.NavigateTo(target, replace: true);
        }

        await LoadReferenceAsync();

        _entityId = EntityPreselect is { } preselected && _entities.Any(entity => entity.Id == preselected)
            ? preselected
            : Scope.Resolve(_entities);
        Scope.Remember(_entityId);

        if (_entityId is not null && EntityPreselect != _entityId)
        {
            SyncEntityQuery();
        }

        if (_entityId is not null)
        {
            await LoadBoardAsync();
        }

        _loadedBoard = CurrentBoard;
        _loading = false;
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_loading || !Session.IsAuthenticated)
        {
            return;
        }

        var boardChanged = !string.Equals(_loadedBoard, CurrentBoard, StringComparison.Ordinal);
        var entityPreselected = EntityPreselect is { } selected && selected != _entityId
            && _entities.Any(entity => entity.Id == selected);

        if (!boardChanged && !entityPreselected)
        {
            return;
        }

        if (boardChanged)
        {
            _loadedBoard = CurrentBoard;
            _search = "";
            _overdueOnly = false;
            _openMenuKey = null;
            _dragCard = null;
            _hoveredColumn = null;
            _actionProblem = null;
            _failedCard = null;
        }

        if (entityPreselected)
        {
            _entityId = EntityPreselect;
            Scope.Remember(_entityId);
            _salesOrders = [];
            _purchaseOrders = [];
            _productionOrders = [];
            _openMenuKey = null;
            _failedCard = null;
            _actionProblem = null;
        }

        await LoadBoardAsync();
    }

    private async Task LoadReferenceAsync()
    {
        _pageProblem = null;
        _referenceProblem = null;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value
            .Where(entity => string.Equals(entity.Status, "active", StringComparison.Ordinal))
            .OrderBy(entity => entity.Code, StringComparer.Ordinal)
            .ToArray();

        if (Session.HasPermission("masterdata.partner.read"))
        {
            var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");

            if (partners.Ok && partners.Value is not null)
            {
                _partners = partners.Value;
            }
            else
            {
                _referenceProblem ??= partners.Problem;
            }
        }

        if (Session.HasPermission("masterdata.item.read"))
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (items.Ok && items.Value is not null)
            {
                _items = items.Value;
            }
            else
            {
                _referenceProblem ??= items.Problem;
            }
        }
    }

    private async Task LoadBoardAsync()
    {
        _pageProblem = null;
        _accessDenied = false;

        if (_entityId is not { } entityId)
        {
            return;
        }

        if (!Session.HasPermission(ReadPermission))
        {
            _accessDenied = true;
            return;
        }

        switch (CurrentBoard)
        {
            case "procure-to-pay":
                var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");

                if (!orders.Ok || orders.Value is null)
                {
                    _pageProblem = orders.Problem;
                    return;
                }

                _purchaseOrders = orders.Value;
                break;

            case "plan-to-produce":
                var productionOrders = await Api.GetAllAsync<ProductionOrder>($"production-orders?legalEntityId={entityId}");

                if (!productionOrders.Ok || productionOrders.Value is null)
                {
                    _pageProblem = productionOrders.Problem;
                    return;
                }

                _productionOrders = productionOrders.Value;
                break;

            default:
                var salesOrders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");

                if (!salesOrders.Ok || salesOrders.Value is null)
                {
                    _pageProblem = salesOrders.Problem;
                    return;
                }

                _salesOrders = salesOrders.Value;
                break;
        }
    }

    private string ReadPermission => CurrentBoard switch
    {
        "procure-to-pay" => "procurement.read",
        "plan-to-produce" => "manufacturing.read",
        _ => "sales.read"
    };

    private bool CanConfirmSales => Session.HasPermission("sales.order.approve");

    private bool CanReserveSales => Session.HasPermission("sales.order.manage");

    private bool CanCancelSales => Session.HasPermission("sales.order.manage");

    private bool CanIssueProcurement => Session.HasPermission("procurement.order.approve");

    private bool CanCloseProcurement => Session.HasPermission("procurement.order.approve");

    private bool CanManageProcurement => Session.HasPermission("procurement.order.manage");

    private bool CanCancelProcurement => CanManageProcurement;

    private bool CanReleaseProduction => Session.HasPermission("manufacturing.order.approve");

    private bool CanApproveProduction => Session.HasPermission("manufacturing.order.approve");

    private FlowCard SalesCard(SalesOrder order)
    {
        var moves = new List<FlowMove>();
        var canDeliverSales = Session.HasPermission("sales.delivery.manage");
        var stage = StageKeyOf(order.Status, OrderToCashColumns, SalesEndedStatuses);
        var hasBackorder = order.Lines.Any(line =>
            line.OrderedQuantity.Amount
            - line.ReservedQuantity.Amount
            - line.DeliveredQuantity.Amount
            - line.CancelledQuantity.Amount > 0);
        var hasReserved = order.Lines.Any(line => line.ReservedQuantity.Amount > 0);
        var canCancel = CanCancelSales
            && order.Status is "draft" or "confirmed" or "partially_reserved" or "reserved";

        if (CanConfirmSales && order.Status == "draft")
        {
            moves.Add(new FlowMove("confirmed", "Confirm order", FlowAction.Confirm));
        }

        if (CanReserveSales
            && hasBackorder
            && order.Status is "confirmed" or "partially_reserved" or "reserved" or "partially_delivered" or "partially_invoiced")
        {
            var reserveTarget = order.Status is "confirmed" or "partially_reserved" ? "reserved" : stage;
            moves.Add(new FlowMove(reserveTarget, "Reserve stock", FlowAction.Reserve));
        }

        if (canDeliverSales
            && hasReserved
            && order.Status is "partially_reserved" or "reserved" or "partially_delivered" or "partially_invoiced")
        {
            moves.Add(new FlowMove("delivered", "Ship order", FlowAction.Ship));
        }

        if (canCancel)
        {
            moves.Add(new FlowMove("ended", "Cancel order", FlowAction.Cancel));
        }

        var totalLines = order.Lines.Count;
        var coveredLines = order.Lines.Count(line =>
            line.ReservedQuantity.Amount + line.DeliveredQuantity.Amount + line.CancelledQuantity.Amount
            >= line.OrderedQuantity.Amount);
        var deliveredLines = order.Lines.Count(line =>
            line.DeliveredQuantity.Amount > 0
            && line.DeliveredQuantity.Amount + line.CancelledQuantity.Amount >= line.OrderedQuantity.Amount);
        var invoicedLines = order.Lines.Count(line =>
            line.InvoicedQuantity.Amount > 0
            && line.InvoicedQuantity.Amount + line.CancelledQuantity.Amount >= line.OrderedQuantity.Amount);
        var (progressLabel, progress) = stage switch
        {
            "delivered" => ($"{deliveredLines}/{totalLines} lines delivered", Fraction(deliveredLines, totalLines)),
            "invoiced" => ($"{invoicedLines}/{totalLines} lines invoiced", Fraction(invoicedLines, totalLines)),
            _ => ($"{coveredLines}/{totalLines} lines covered", Fraction(coveredLines, totalLines))
        };

        return new FlowCard(
            FlowKind.Sales,
            order.Id,
            order.Version,
            order.OrderNumber,
            PartnerName(order.CustomerId),
            "Sales order",
            order.Status,
            stage,
            ToneOf(stage),
            Display.Money(order.TotalAmount),
            $"Due {Date(order.RequestedDeliveryDate)}",
            order.RequestedDeliveryDate,
            totalLines == 0 ? "" : progressLabel,
            progress,
            $"/sales/orders?entity={order.LegalEntityId}&order={order.Id}",
            moves.Count > 0 ? null : NextHintFor(stage),
            CanFulfilSales(order, canDeliverSales) ? "Fulfil order" : null,
            moves);
    }

    private FlowCard PurchaseCard(PurchaseOrder order)
    {
        var moves = new List<FlowMove>();
        var stage = StageKeyOf(order.Status, ProcureToPayColumns, ProcurementEndedStatuses);
        var selfBlocked = order.CreatedBy == Session.UserId && order.Status is "submitted" or "pending_approval";
        var issued = order.Status is "submitted" or "pending_approval" or "approved";
        var canCancel = CanCancelProcurement
            && (order.Status is "draft" or "submitted" or "approved" or "issued"
                || (order.Status == "partially_received" && CanIssueProcurement));

        if (CanManageProcurement && order.Status == "draft")
        {
            moves.Add(new FlowMove("approval", "Submit order", FlowAction.Submit));
        }

        if (CanIssueProcurement && issued && !selfBlocked)
        {
            moves.Add(new FlowMove("issued", "Issue order", FlowAction.Issue));
        }

        if (CanIssueProcurement && !selfBlocked && order.Status is "submitted" or "pending_approval")
        {
            moves.Add(new FlowMove("draft", "Reject order", FlowAction.Reject));
        }

        if (Session.HasPermission("procurement.receipt.post")
            && order.Status is "issued" or "partially_received"
            && order.Lines.Any(line => line.RemainingQuantity.Amount > 0))
        {
            moves.Add(new FlowMove("received", "Receive goods", FlowAction.Receive));
        }

        if (CanCloseProcurement
            && (order.Status == "fully_received"
                || (order.Status == "partially_received"
                    && order.Lines.All(line => line.RemainingQuantity.Amount <= 0))))
        {
            moves.Add(new FlowMove("closed", "Close order", FlowAction.Close));
        }

        if (canCancel)
        {
            moves.Add(new FlowMove("ended", "Cancel order", FlowAction.Cancel));
        }

        var totalLines = order.Lines.Count;
        var receivedLines = order.Lines.Count(line =>
            line.ReceivedQuantity.Amount > 0 && line.RemainingQuantity.Amount <= 0);
        var uoms = order.Lines.Select(line => line.Uom).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var orderedTotal = order.Lines.Sum(line => line.OrderedQuantity.Amount);
        var receivedTotal = order.Lines.Sum(line => Math.Min(line.ReceivedQuantity.Amount, line.OrderedQuantity.Amount));
        var singleUom = uoms.Length == 1;
        var progressLabel = totalLines == 0
            ? ""
            : singleUom
                ? $"{Number(receivedTotal)}/{Number(orderedTotal)} {uoms[0]} received"
                : $"{receivedLines}/{totalLines} lines fully received";
        var progress = singleUom
            ? (orderedTotal <= 0 ? 0 : Math.Clamp((double)(receivedTotal / orderedTotal), 0, 1))
            : Fraction(receivedLines, totalLines);

        var canIssue = !selfBlocked && CanIssueProcurement;
        var hasOutstanding = order.Lines.Any(line => line.RemainingQuantity.Amount > 0);
        var canReceive = Session.HasPermission("procurement.receipt.post");
        var chainLabel = order.Status switch
        {
            "approved" when canIssue && (!hasOutstanding || canReceive) => "Issue & receive",
            "issued" or "partially_received" when hasOutstanding && canReceive => "Receive all",
            "submitted" or "pending_approval" when canIssue && (!hasOutstanding || canReceive) => "Issue & receive",
            _ => null
        };

        var hint = order.Status == "draft"
            ? moves.Count > 0 ? null : "Submit the order in Procurement."
            : selfBlocked
                ? "Awaiting another approver to issue."
                : moves.Count > 0 ? null : NextHintFor(stage);

        return new FlowCard(
            FlowKind.Procurement,
            order.Id,
            order.Version,
            order.DocumentNumber,
            PartnerName(order.SupplierId),
            "Purchase order",
            order.Status,
            stage,
            ToneOf(stage),
            Display.Money(order.OrderedTotal),
            $"Promised {Date(order.PromisedDate)}",
            order.PromisedDate,
            progressLabel,
            progress,
            $"/procurement/orders?entity={order.LegalEntityId}&order={order.Id}",
            hint,
            chainLabel,
            moves);
    }

    private FlowCard ProductionCard(ProductionOrder order)
    {
        var moves = new List<FlowMove>();
        var ended = ManufacturingEndedStatuses.Contains(order.Status, StringComparer.Ordinal);

        if (CanReleaseProduction && order.Status is "draft" or "planned")
        {
            moves.Add(new FlowMove("released", "Release order", FlowAction.Release));
        }

        if (Session.HasPermission("manufacturing.order.manage") && order.Status == "released")
        {
            moves.Add(new FlowMove("running", "Run production", FlowAction.Run));
        }

        if (CanApproveProduction && order.Status == "in_progress")
        {
            moves.Add(new FlowMove("completed", "Complete order", FlowAction.Complete));
        }

        if (CanApproveProduction && order.Status == "completed")
        {
            moves.Add(new FlowMove("closed", "Close order", FlowAction.Close));
        }

        var executed = order.OutputQuantity.Amount > 0
            || order.MaterialRequirements.Any(material => material.ConsumedQuantity.Amount > 0);

        if (CanApproveProduction && !ended && !executed && order.Status is not ("completed" or "closed"))
        {
            moves.Add(new FlowMove("ended", "Cancel order", FlowAction.Cancel));
        }

        var planned = order.PlannedQuantity.Amount;
        var output = order.OutputQuantity.Amount;
        var stage = StageKeyOf(order.Status, PlanToProduceColumns, ManufacturingEndedStatuses);
        var hint = order.Status == "on_hold"
            ? "This order is on hold. Open Manufacturing to review it."
            : moves.Count > 0 ? null : NextHintFor(stage);
        var chainLabel = CanApproveProduction
            && Session.HasPermission("manufacturing.order.manage")
            && order.Status is "draft" or "planned" or "released" or "in_progress"
            ? "Run order"
            : null;

        return new FlowCard(
            FlowKind.Manufacturing,
            order.Id,
            order.Version,
            order.OrderNumber,
            ItemName(order.OutputItemId),
            "Production order",
            order.Status,
            stage,
            ToneOf(stage),
            Display.Quantity(order.PlannedQuantity),
            $"Finish {Date(order.PlannedFinish)}",
            order.PlannedFinish,
            planned <= 0 ? "" : $"{Display.Quantity(order.OutputQuantity)} of {Display.Quantity(order.PlannedQuantity)}",
            planned <= 0 ? 0 : Math.Clamp((double)(output / planned), 0, 1),
            $"/manufacturing/orders?entity={order.LegalEntityId}&order={order.Id}",
            hint,
            chainLabel,
            moves);
    }

    private static string StageKeyOf(string status, IReadOnlyList<FlowColumn> columns, IReadOnlyList<string> endedStatuses)
    {
        if (endedStatuses.Contains(status, StringComparer.Ordinal))
        {
            return "ended";
        }

        return columns.FirstOrDefault(column => column.Statuses.Contains(status, StringComparer.Ordinal))?.Key ?? "ended";
    }

    private bool CanFulfilSales(SalesOrder order, bool canDeliver)
    {
        var hasBackorder = order.Lines.Any(line =>
            line.OrderedQuantity.Amount
            - line.ReservedQuantity.Amount
            - line.DeliveredQuantity.Amount
            - line.CancelledQuantity.Amount > 0);
        var hasReserved = order.Lines.Any(line => line.ReservedQuantity.Amount > 0);

        return order.Status switch
        {
            "draft" => CanConfirmSales && CanReserveSales,
            "confirmed" or "partially_reserved" => CanReserveSales || (canDeliver && hasReserved),
            "reserved" => canDeliver && hasReserved,
            "partially_delivered" or "partially_invoiced" => (canDeliver && hasReserved) || (CanReserveSales && hasBackorder),
            _ => false
        };
    }

    private string? NextHintFor(string stageKey) => CurrentBoard switch
    {
        "procure-to-pay" => stageKey switch
        {
            "approval" => "An approver must issue or reject this order.",
            "issued" or "receiving" => "Post a goods receipt in Procurement.",
            "received" => "Close the order in Procurement.",
            _ => null
        },
        "plan-to-produce" => stageKey switch
        {
            "planned" => "Release the order in Manufacturing.",
            "released" => "Report progress in Manufacturing.",
            "running" => "Complete the order in Manufacturing.",
            "completed" => "Close the order in Manufacturing.",
            _ => null
        },
        _ => stageKey switch
        {
            "draft" => "Confirm the order in Sales.",
            "confirmed" => "Reserve stock from Sales or the Flow board.",
            "reserved" => "Deliver from Sales to move this order on.",
            "partially_delivered" => "Reserve or ship the remaining quantity in Sales.",
            "partially_invoiced" => "Finish deliveries and invoice requests in Sales.",
            "delivered" => "Review or retry the invoice request in Sales.",
            "invoiced" or "completed" => "Open Sales to review this order.",
            _ => null
        }
    };

    private static string ToneOf(string stageKey) => stageKey switch
    {
        "ended" => "ended",
        "closed" or "completed" or "invoiced" or "received" or "delivered" => "done",
        "reserved" or "issued" or "receiving" or "running" => "work",
        "confirmed" or "approved" or "released" => "open",
        _ => "draft"
    };

    private string PartnerName(Guid partnerId) =>
        _partners.FirstOrDefault(partner => partner.Id == partnerId)?.Name ?? "Unknown partner";

    private string ItemName(Guid itemId) =>
        _items.FirstOrDefault(item => item.Id == itemId)?.Name ?? "Unknown item";

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static double Fraction(int done, int total) => total == 0 ? 0 : (double)done / total;

    private static string Number(decimal value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private void StartDrag(FlowCard card)
    {
        if (card.Moves.Count == 0)
        {
            return;
        }

        _openMenuKey = null;
        _dragCard = card;
        _hoveredColumn = null;
    }

    private void EndDrag()
    {
        _dragCard = null;
        _hoveredColumn = null;
    }

    private void EnterColumn(FlowColumn column)
    {
        if (_dragCard is null)
        {
            return;
        }

        _hoveredColumn = column.Key;
    }

    private void LeaveColumn(FlowColumn column)
    {
        if (string.Equals(_hoveredColumn, column.Key, StringComparison.Ordinal))
        {
            _hoveredColumn = null;
        }
    }

    private FlowMove? MoveTo(FlowColumn column) =>
        _dragCard?.Moves.FirstOrDefault(move => string.Equals(move.ColumnKey, column.Key, StringComparison.Ordinal));

    private string ColumnClass(FlowColumn column)
    {
        if (_dragCard is null)
        {
            return string.Equals(column.Key, "ended", StringComparison.Ordinal)
                ? "border-dashed border-line bg-surface"
                : "border-line bg-surface-2";
        }

        if (MoveTo(column) is null)
        {
            return "border-line bg-surface-2 opacity-50";
        }

        return string.Equals(_hoveredColumn, column.Key, StringComparison.Ordinal)
            ? "is-target border-solid border-accent bg-accent-soft shadow-[0_0_0_2px_var(--color-accent)]"
            : "is-target border-dashed border-accent bg-accent-soft";
    }

    private static string DotTone(string tone) => tone switch
    {
        "open" => "bg-accent",
        "work" => "bg-warn",
        "done" => "bg-success",
        "ended" => "bg-muted",
        "danger" => "bg-danger",
        _ => "bg-line-strong"
    };

    private static string CardTone(string tone) => tone switch
    {
        "open" => "border-l-accent",
        "work" => "border-l-warn",
        "done" => "border-l-success",
        "ended" => "border-l-muted",
        "danger" => "border-l-danger",
        _ => "border-l-line-strong"
    };

    private string? DropHint(FlowColumn column) =>
        MoveTo(column) is { } move ? $"Drop to {move.Label.ToLowerInvariant()}" : null;

    private async Task DropOnColumnAsync(FlowColumn column)
    {
        if (_dragCard is not { } card || MoveTo(column) is not { } move)
        {
            EndDrag();
            return;
        }

        _dragCard = null;
        _hoveredColumn = null;
        await ExecuteMoveAsync(card, move);
    }

    private async Task ExecuteMoveAsync(FlowCard card, FlowMove move)
    {
        if (_busyKey is not null)
        {
            return;
        }

        _openMenuKey = null;
        await CloseFlowMenusAsync();

        if (move.Action == FlowAction.Cancel)
        {
            OpenCancelDialog(card, move);
            return;
        }

        if (move.Action == FlowAction.Reject)
        {
            OpenRejectDialog(card, move);
            return;
        }

        if (move.Action == FlowAction.Ship)
        {
            _actionProblem = null;
            _failedCard = null;
            _shipOrder = _salesOrders.FirstOrDefault(order => order.Id == card.Id);
            return;
        }

        if (move.Action == FlowAction.Receive)
        {
            _actionProblem = null;
            _failedCard = null;
            _receiveOrder = _purchaseOrders.FirstOrDefault(order => order.Id == card.Id);
            return;
        }

        if (move.Action == FlowAction.Run)
        {
            _actionProblem = null;
            _failedCard = null;
            _runOrder = _productionOrders.FirstOrDefault(order => order.Id == card.Id);
            return;
        }

        await RunMoveAsync(card, move, null);
    }

    private void OpenCancelDialog(FlowCard card, FlowMove move)
    {
        _dialogReason = "";
        _dialogError = null;
        var reasonRequired = card.Kind == FlowKind.Manufacturing;
        var showReason = card.Kind is FlowKind.Sales or FlowKind.Manufacturing;
        var prompt = reasonRequired
            ? "Cancelling releases the remaining work. A reason is recorded in the audit trail and is required here."
            : card.Kind == FlowKind.Sales
                ? "Cancelling releases the remaining work. A reason is recorded in the audit trail when you give one."
                : "Cancelling releases the remaining quantity and closes the order.";

        _dialog = new FlowDialog(
            card,
            move,
            false,
            $"Cancel {card.Number}?",
            prompt,
            reasonRequired,
            showReason,
            "Cancel document");
    }

    private void OpenRejectDialog(FlowCard card, FlowMove move)
    {
        _dialogReason = "";
        _dialogError = null;
        _dialog = new FlowDialog(
            card,
            move,
            false,
            $"Reject {card.Number}?",
            "Rejecting returns this purchase order to Draft with a reason recorded in the audit trail.",
            true,
            true,
            "Reject order");
    }

    private void OpenCreditDialog(FlowCard card, FlowMove move, ApiProblem problem)
    {
        _dialogReason = "";
        _dialogError = null;
        _dialog = new FlowDialog(
            card,
            move,
            true,
            $"Credit check blocked {card.Number}",
            $"{problem.Detail} Record a credit override reason to continue; the override is audited against your account.",
            true,
            true,
            "Override and confirm");
    }

    private void CloseDialog()
    {
        _dialog = null;
        _dialogReason = "";
        _dialogError = null;
    }

    private async Task ConfirmDialogAsync()
    {
        if (_dialog is not { } dialog)
        {
            return;
        }

        if (dialog.ReasonRequired && string.IsNullOrWhiteSpace(_dialogReason))
        {
            _dialogError = "Enter a reason before continuing.";
            return;
        }

        var reason = _dialogReason.Trim();
        CloseDialog();
        await RunMoveAsync(dialog.Card, dialog.Move, reason.Length == 0 ? null : reason);
    }

    private async Task RunMoveAsync(FlowCard card, FlowMove move, string? reason)
    {
        _busyKey = card.Key;
        _actionProblem = null;
        _failedCard = null;

        var problem = card.Kind switch
        {
            FlowKind.Procurement => await PostProcurementMoveAsync(card, move, reason),
            FlowKind.Manufacturing => await PostProductionMoveAsync(card, move, reason),
            _ => await PostSalesMoveAsync(card, move, reason)
        };

        _busyKey = null;

        if (problem is not null)
        {
            if (move.Action == FlowAction.Confirm
                && card.Kind == FlowKind.Sales
                && string.Equals(problem.Code, "SALES_CREDIT_BLOCKED", StringComparison.Ordinal))
            {
                OpenCreditDialog(card, move, problem);
                return;
            }

            _failedCard = card;
            _actionProblem = problem;

            if (problem.Status is 409 or 412)
            {
                await LoadBoardAsync();
            }

            return;
        }

        if (move.Action == FlowAction.Cancel)
        {
            _showEnded = true;
        }

        var current = AllCards.FirstOrDefault(candidate => candidate.Kind == card.Kind && candidate.Id == card.Id);
        var placement = current is null ? "the next stage" : Display.Label(current.Status);
        var suffix = move.Action == FlowAction.Confirm && reason is not null ? " with a credit override reason" : "";
        ShowToast($"{card.Number} moved to {placement}{suffix}.", current?.OpenHref);
        await CloseFlowMenusAsync();
    }

    private async Task<ApiProblem?> PostSalesMoveAsync(FlowCard card, FlowMove move, string? reason)
    {
        switch (move.Action)
        {
            case FlowAction.Confirm:
                var confirmed = await Api.PostAsync<SalesOrder>(
                    $"sales-orders/{card.Id}/confirm",
                    new { overrideReason = reason },
                    ifMatch: card.Version);

                if (!confirmed.Ok || confirmed.Value is null)
                {
                    return confirmed.Problem;
                }

                Replace(_salesOrders, confirmed.Value, order => order.Id);
                return null;

            case FlowAction.Reserve:
                var body = await Chains.ReserveAsync(card.Id, CancellationToken.None);

                if (body.Problem is not null)
                {
                    return body.Problem;
                }

                var reserved = await Api.PostAsync<SalesOrder>(
                    $"sales-orders/{card.Id}/reserve",
                    body.Body,
                    ifMatch: card.Version);

                if (!reserved.Ok || reserved.Value is null)
                {
                    return reserved.Problem;
                }

                Replace(_salesOrders, reserved.Value, order => order.Id);
                return null;

            case FlowAction.Cancel:
                var cancelled = await Api.PostAsync<SalesOrder>(
                    $"sales-orders/{card.Id}/cancel",
                    new { reason },
                    ifMatch: card.Version);

                if (!cancelled.Ok || cancelled.Value is null)
                {
                    return cancelled.Problem;
                }

                Replace(_salesOrders, cancelled.Value, order => order.Id);
                return null;

            default:
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", "That action does not apply to a sales order.", 400, new Dictionary<string, string>());
        }
    }

    private async Task<ApiProblem?> PostProcurementMoveAsync(FlowCard card, FlowMove move, string? reason)
    {
        switch (move.Action)
        {
            case FlowAction.Submit:
                var submitted = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/submit",
                    idempotencyKey: NewKey("purchase_order_submit"),
                    ifMatch: card.Version);

                if (!submitted.Ok || submitted.Value is null)
                {
                    return submitted.Problem;
                }

                Replace(_purchaseOrders, submitted.Value, order => order.Id);
                return null;

            case FlowAction.Reject:
                var rejected = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/reject",
                    new { reason },
                    idempotencyKey: NewKey("purchase_order_reject"),
                    ifMatch: card.Version);

                if (!rejected.Ok || rejected.Value is null)
                {
                    return rejected.Problem;
                }

                Replace(_purchaseOrders, rejected.Value, order => order.Id);
                return null;

            case FlowAction.Issue:
                var issued = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/issue",
                    idempotencyKey: NewKey("purchase_order_issue"),
                    ifMatch: card.Version);

                if (!issued.Ok || issued.Value is null)
                {
                    return issued.Problem;
                }

                Replace(_purchaseOrders, issued.Value, order => order.Id);
                return null;

            case FlowAction.Close:
                var closed = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/close",
                    idempotencyKey: NewKey("purchase_order_close"),
                    ifMatch: card.Version);

                if (!closed.Ok || closed.Value is null)
                {
                    return closed.Problem;
                }

                Replace(_purchaseOrders, closed.Value, order => order.Id);
                return null;

            case FlowAction.Cancel:
                var cancelled = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/cancel",
                    idempotencyKey: NewKey("purchase_order_cancel"),
                    ifMatch: card.Version);

                if (!cancelled.Ok || cancelled.Value is null)
                {
                    return cancelled.Problem;
                }

                Replace(_purchaseOrders, cancelled.Value, order => order.Id);
                return null;

            default:
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", "That action does not apply to a purchase order.", 400, new Dictionary<string, string>());
        }
    }

    private async Task<ApiProblem?> PostProductionMoveAsync(FlowCard card, FlowMove move, string? reason)
    {
        switch (move.Action)
        {
            case FlowAction.Release:
                var released = await Api.PostAsync<ProductionOrder>(
                    $"production-orders/{card.Id}/release",
                    idempotencyKey: NewKey("production_release"),
                    ifMatch: card.Version);

                if (!released.Ok || released.Value is null)
                {
                    return released.Problem;
                }

                Replace(_productionOrders, released.Value, order => order.Id);
                return null;

            case FlowAction.Close:
                var closed = await Api.PostAsync<ProductionOrder>(
                    $"production-orders/{card.Id}/close",
                    idempotencyKey: NewKey("production_close"),
                    ifMatch: card.Version);

                if (!closed.Ok || closed.Value is null)
                {
                    return closed.Problem;
                }

                Replace(_productionOrders, closed.Value, order => order.Id);
                return null;

            case FlowAction.Complete:
                var completed = await Api.PostAsync<ProductionOrder>(
                    $"production-orders/{card.Id}/complete",
                    idempotencyKey: NewKey("production_complete"),
                    ifMatch: card.Version);

                if (!completed.Ok || completed.Value is null)
                {
                    return completed.Problem;
                }

                Replace(_productionOrders, completed.Value, order => order.Id);
                return null;

            case FlowAction.Cancel:
                var cancelled = await Api.PostAsync<ProductionOrder>(
                    $"production-orders/{card.Id}/cancel",
                    new { reason },
                    idempotencyKey: NewKey("production_cancel"),
                    ifMatch: card.Version);

                if (!cancelled.Ok || cancelled.Value is null)
                {
                    return cancelled.Problem;
                }

                Replace(_productionOrders, cancelled.Value, order => order.Id);
                return null;

            default:
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", "That action does not apply to a production order.", 400, new Dictionary<string, string>());
        }
    }

    private static void Replace<T>(List<T> list, T value, Func<T, Guid> key)
    {
        var index = list.FindIndex(candidate => key(candidate) == key(value));

        if (index >= 0)
        {
            list[index] = value;
        }
        else
        {
            list.Add(value);
        }
    }

    private async Task EntityChangedAsync()
    {
        Scope.Remember(_entityId);
        SyncEntityQuery();
        _salesOrders = [];
        _purchaseOrders = [];
        _productionOrders = [];
        _openMenuKey = null;
        _failedCard = null;
        _actionProblem = null;
        await LoadBoardAsync();
    }

    private void SyncEntityQuery()
    {
        var target = Nav.GetUriWithQueryParameter("entity", _entityId?.ToString());

        if (!string.Equals(target, Nav.Uri, StringComparison.Ordinal))
        {
            Nav.NavigateTo(target, replace: true);
        }
    }

    private async Task RefreshAsync()
    {
        _actionProblem = null;
        _failedCard = null;
        await LoadBoardAsync();
    }

    private void ClearSearch() => _search = "";

    private void ClearFilters()
    {
        _search = "";
        _overdueOnly = false;
    }

    private async Task CompleteShipAsync(string message)
    {
        _shipOrder = null;
        await LoadBoardAsync();
        ShowToast(message, null);
    }

    private void CloseShipSheet() => _shipOrder = null;

    private async Task CompleteReceiveAsync(string message)
    {
        _receiveOrder = null;
        await LoadBoardAsync();
        ShowToast(message, null);
    }

    private void CloseReceiveSheet() => _receiveOrder = null;

    private async Task CompleteRunAsync(string message)
    {
        _runOrder = null;
        await LoadBoardAsync();
        ShowToast(message, null);
    }

    private void CloseRunSheet() => _runOrder = null;

    private void ShowToast(string message, string? href)
    {
        _toast = message;
        _toastHref = href;
        _toastExpiry?.Cancel();
        _toastExpiry = new CancellationTokenSource();
        _ = HideToastAsync(_toastExpiry.Token);
    }

    private async Task HideToastAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(7), token);
            await InvokeAsync(() =>
            {
                _toast = null;
                _toastHref = null;
                StateHasChanged();
            });
        }
        catch (TaskCanceledException)
        {
            return;
        }
    }

    private void DismissToast()
    {
        _toastExpiry?.Cancel();
        _toast = null;
        _toastHref = null;
    }

    private async Task CloseFlowMenusAsync() =>
        await CircuitClosed.IgnoreAsync(() => JS.InvokeVoidAsync("mwShell.closeFlowMenus").AsTask());

    private static string NewKey(string kind) => $"flow:{kind}:{Guid.NewGuid():N}:1";

    private async Task OpenChainAsync(FlowCard card)
    {
        _openMenuKey = null;
        await CloseFlowMenusAsync();

        var plan = card.Kind switch
        {
            FlowKind.Procurement => _purchaseOrders.FirstOrDefault(order => order.Id == card.Id) is { } purchase
                ? Chains.PlanReceive(purchase)
                : null,
            FlowKind.Manufacturing => _productionOrders.FirstOrDefault(order => order.Id == card.Id) is { } production
                ? Chains.PlanProduction(production)
                : null,
            _ => _salesOrders.FirstOrDefault(order => order.Id == card.Id) is { } sales
                ? Chains.PlanSales(sales)
                : null
        };

        if (plan is null)
        {
            return;
        }

        _chainCard = card;
        _chainPlan = plan;
        _chainProgress = [];
        _chainResult = null;
    }

    private void CloseChain()
    {
        _chainCard = null;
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
        if (_chainCard is not { } card || _chainBusy)
        {
            return;
        }

        _chainBusy = true;
        _chainResult = null;
        _chainToken?.Cancel();
        _chainToken = new CancellationTokenSource();
        var token = _chainToken.Token;

        try
        {
            var result = card.Kind switch
            {
                FlowKind.Procurement => await ConfirmProcurementChainAsync(card, token),
                FlowKind.Manufacturing => await ConfirmProductionChainAsync(card, token),
                _ => await ConfirmSalesChainAsync(card, token)
            };

            if (result is null)
            {
                CloseChain();
                await LoadBoardAsync();
                return;
            }

            if (result.Ok)
            {
                CloseChain();
                await LoadBoardAsync();
                ShowToast(result.Summary, null);
                return;
            }

            _chainResult = result;
            await LoadBoardAsync();

            if (result.Problem is { } problem
                && card.Kind == FlowKind.Sales
                && string.Equals(problem.Code, "SALES_CREDIT_BLOCKED", StringComparison.Ordinal))
            {
                CloseChain();
                var fresh = AllCards.FirstOrDefault(candidate => candidate.Kind == card.Kind && candidate.Id == card.Id) ?? card;
                OpenCreditDialog(fresh, new FlowMove("confirmed", "Confirm order", FlowAction.Confirm), problem);
            }
        }
        finally
        {
            _chainBusy = false;
        }
    }

    private async Task<ChainResult?> ConfirmProcurementChainAsync(FlowCard card, CancellationToken token)
    {
        return _purchaseOrders.FirstOrDefault(candidate => candidate.Id == card.Id) is { } order
            ? await Chains.ReceivePurchaseAsync(order, ReportChainStepAsync, token)
            : null;
    }

    private async Task<ChainResult?> ConfirmProductionChainAsync(FlowCard card, CancellationToken token)
    {
        return _productionOrders.FirstOrDefault(candidate => candidate.Id == card.Id) is { } order
            ? await Chains.RunProductionAsync(order, ReportChainStepAsync, token)
            : null;
    }

    private async Task<ChainResult?> ConfirmSalesChainAsync(FlowCard card, CancellationToken token)
    {
        return _salesOrders.FirstOrDefault(candidate => candidate.Id == card.Id) is { } order
            ? await Chains.FulfilSalesAsync(order, ReportChainStepAsync, token)
            : null;
    }

    public void Dispose()
    {
        _toastExpiry?.Cancel();
        _chainToken?.Cancel();
        _chainToken?.Dispose();
    }

    private enum FlowKind
    {
        Sales,
        Procurement,
        Manufacturing
    }

    private enum FlowAction
    {
        Confirm,
        Reserve,
        Submit,
        Reject,
        Issue,
        Close,
        Release,
        Ship,
        Receive,
        Run,
        Complete,
        Cancel
    }

    private sealed record FlowColumn(
        string Key,
        string Label,
        string EmptyHint,
        string Tone,
        IReadOnlyList<string> Statuses);

    private sealed record FlowMove(string ColumnKey, string Label, FlowAction Action);

    private sealed record FlowCard(
        FlowKind Kind,
        Guid Id,
        int Version,
        string Number,
        string Party,
        string KindLabel,
        string Status,
        string StageKey,
        string Tone,
        string Amount,
        string DateLabel,
        DateOnly SortDate,
        string ProgressLabel,
        double Progress,
        string OpenHref,
        string? NextHint,
        string? ChainLabel,
        IReadOnlyList<FlowMove> Moves)
    {
        public string Key => $"{(int)Kind}:{Id}";
    }

    private sealed record FlowDialog(
        FlowCard Card,
        FlowMove Move,
        bool CreditOverride,
        string Title,
        string Prompt,
        bool ReasonRequired,
        bool ShowReason,
        string ConfirmLabel);
}