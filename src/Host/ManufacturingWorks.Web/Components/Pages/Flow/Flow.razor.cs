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

    private string CurrentBoard => WorkflowCatalog.ResolveBoard(Board);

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
        WorkflowCatalog.ProcureToPayBoard => UiText.T("Procure to pay"),
        WorkflowCatalog.PlanToProduceBoard => UiText.T("Plan to produce"),
        _ => UiText.T("Order to cash")
    };

    private string BoardSubtitle => CurrentBoard switch
    {
        WorkflowCatalog.ProcureToPayBoard => UiText.T("Move purchase orders from approval through goods receipt and closing."),
        WorkflowCatalog.PlanToProduceBoard => UiText.T("Release, execute, and close shop-floor production orders."),
        _ => UiText.T("Progress sales orders from confirmation and stock reservation through delivery.")
    };

    private string ModuleHref
    {
        get
        {
            var path = CurrentBoard switch
            {
                WorkflowCatalog.ProcureToPayBoard => "/procurement/orders",
                WorkflowCatalog.PlanToProduceBoard => "/manufacturing/orders",
                _ => "/sales/orders"
            };

            return _entityId is { } entityId ? $"{path}?entity={entityId}" : path;
        }
    }

    private string ModuleLabel => CurrentBoard switch
    {
        WorkflowCatalog.ProcureToPayBoard => UiText.T("Purchase orders"),
        WorkflowCatalog.PlanToProduceBoard => UiText.T("Production orders"),
        _ => UiText.T("Sales orders")
    };

    private string? ChainProblemHref => _chainResult?.Problem?.Code switch
    {
        "FLOW_QUALITY_HOLD" => _entityId is { } entityId ? $"/quality/inspections?entity={entityId}" : "/quality/inspections",
        null => null,
        _ => ModuleHref
    };

    private IReadOnlyList<FlowColumn> CurrentColumns => WorkflowCatalog.ColumnsFor(CurrentBoard);

    private IReadOnlyList<FlowColumn> VisibleColumns => ShowEndedColumn
        ? [.. CurrentColumns, WorkflowCatalog.EndedColumn]
        : CurrentColumns;

    private bool ShowEndedColumn =>
        _showEnded || (_dragCard?.Moves.Any(move => move.ColumnKey == "ended") ?? false);

    private bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(_search) || _overdueOnly;

    private IReadOnlyList<FlowCard> AllCards => CurrentBoard switch
    {
        WorkflowCatalog.ProcureToPayBoard => _purchaseOrders.Select(PurchaseCard).OrderBy(card => card.SortDate).ToArray(),
        WorkflowCatalog.PlanToProduceBoard => _productionOrders.Select(ProductionCard).OrderBy(card => card.SortDate).ToArray(),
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
        !string.Equals(UiText.T(column.Label), Display.Label(card.Status), StringComparison.OrdinalIgnoreCase);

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
            || !WorkflowCatalog.IsKnownBoard(CurrentBoard)
            || !string.Equals(Board, CurrentBoard, StringComparison.OrdinalIgnoreCase))
        {
            var target = EntityPreselect is { } preselectedEntity
                ? $"/flow/{CurrentBoard}?entity={preselectedEntity}"
                : $"/flow/{CurrentBoard}";
            Nav.NavigateTo(target, replace: true);
        }

        Scope.Changed += HandleScopeChanged;

        await LoadReferenceAsync();

        _entityId = await ResolveEntityAsync();
        Scope.Remember(_entityId);

        if (EntityPreselect != _entityId)
        {
            SyncEntityQuery();
        }

        await LoadBoardAsync();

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
        var requestedValid = EntityPreselect is { } requested
            && _entities.Any(entity => entity.Id == requested);
        var entityInvalid = EntityPreselect is not null && !requestedValid;
        var entityPreselected = requestedValid && EntityPreselect != _entityId;

        if (!boardChanged && !entityPreselected && !entityInvalid)
        {
            if (EntityPreselect is null && _entityId is not null)
            {
                SyncEntityQuery();
            }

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

        if (entityInvalid)
        {
            _entityId = await ResolveEntityAsync();
            Scope.Remember(_entityId);
            SyncEntityQuery();
            ClearBoard();
        }
        else if (entityPreselected)
        {
            _entityId = EntityPreselect;
            Scope.Remember(_entityId);
            ClearBoard();
        }

        await LoadBoardAsync();
    }

    private async Task<Guid?> ResolveEntityAsync()
    {
        if (EntityPreselect is { } requested && _entities.Any(entity => entity.Id == requested))
        {
            return requested;
        }

        return await Scope.ResolveAsync(_entities);
    }

    private void ClearBoard()
    {
        _salesOrders = [];
        _purchaseOrders = [];
        _productionOrders = [];
        _openMenuKey = null;
        _failedCard = null;
        _actionProblem = null;
    }

    private void HandleScopeChanged()
    {
        if (_loading || !Session.IsAuthenticated)
        {
            return;
        }

        var selected = Scope.LegalEntityId;

        if (selected == _entityId)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            if (selected == _entityId)
            {
                return;
            }

            if (selected is { } entityId && !_entities.Any(entity => entity.Id == entityId))
            {
                await LoadReferenceAsync();
            }

            _entityId = selected is { } entity && _entities.Any(candidate => candidate.Id == entity)
                ? entity
                : await ResolveEntityAsync();

            if (_entityId is not null)
            {
                Scope.Remember(_entityId);
            }

            SyncEntityQuery();
            ClearBoard();
            await LoadBoardAsync();
            StateHasChanged();
        });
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
            _accessDenied = true;
            ClearBoard();
            return;
        }

        if (!Session.HasPermission(ReadPermission))
        {
            _accessDenied = true;
            return;
        }

        switch (CurrentBoard)
        {
            case WorkflowCatalog.ProcureToPayBoard:
                var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");

                if (!orders.Ok || orders.Value is null)
                {
                    _pageProblem = orders.Problem;
                    return;
                }

                _purchaseOrders = orders.Value
                    .Where(order => order.LegalEntityId == entityId)
                    .ToList();
                break;

            case WorkflowCatalog.PlanToProduceBoard:
                var productionOrders = await Api.GetAllAsync<ProductionOrder>($"production-orders?legalEntityId={entityId}");

                if (!productionOrders.Ok || productionOrders.Value is null)
                {
                    _pageProblem = productionOrders.Problem;
                    return;
                }

                _productionOrders = productionOrders.Value
                    .Where(order => order.LegalEntityId == entityId)
                    .ToList();
                break;

            default:
                var salesOrders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");

                if (!salesOrders.Ok || salesOrders.Value is null)
                {
                    _pageProblem = salesOrders.Problem;
                    return;
                }

                _salesOrders = salesOrders.Value
                    .Where(order => order.LegalEntityId == entityId)
                    .ToList();
                break;
        }
    }

    private string ReadPermission => CurrentBoard switch
    {
        WorkflowCatalog.ProcureToPayBoard => "procurement.read",
        WorkflowCatalog.PlanToProduceBoard => "manufacturing.read",
        _ => "sales.read"
    };

    private bool CanManageSales => Chains.CanManageSalesOrders;

    private bool CanDeliverSales => Chains.CanDeliverSalesOrders;

    private bool CanConfirmSales => CanManageSales;

    private bool CanReserveSales => CanManageSales;

    private bool CanCancelSales => CanManageSales;

    private bool CanIssueProcurement => Chains.CanIssuePurchaseOrders;

    private bool CanRejectProcurement => Chains.CanApprovePurchaseOrders;

    private bool CanCloseProcurement => Chains.CanClosePurchaseOrders;

    private bool CanManageProcurement => Chains.CanManagePurchaseOrders;

    private bool CanCancelProcurement => Chains.CanCancelPurchaseOrders;

    private bool CanReceiveProcurement => Chains.CanReceivePurchaseOrders;

    private bool CanManageProduction => Chains.CanManageProductionOrders;

    private bool CanReleaseProduction => Chains.CanReleaseProductionOrders;

    private bool CanCompleteProduction => Chains.CanCompleteProductionOrders;

    private bool CanCloseProduction => Chains.CanCloseProductionOrders;

    private bool CanCancelProduction => Chains.CanCancelProductionOrders;

    private FlowCard SalesCard(SalesOrder order)
    {
        var moves = new List<FlowMove>();
        var canDeliverSales = CanDeliverSales;
        var stage = WorkflowCatalog.StageKeyFor(WorkflowCatalog.OrderToCashBoard, order.Status);
        var hasBackorder = order.Lines.Any(line =>
            line.OrderedQuantity.Amount
            - line.ReservedQuantity.Amount
            - line.DeliveredQuantity.Amount
            - line.CancelledQuantity.Amount > 0);
        var hasReserved = order.Lines.Any(line => line.ReservedQuantity.Amount > 0);
        var canCancel = CanCancelSales
            && WorkflowCatalog.SalesCanCancel(order.Status);

        if (CanConfirmSales && WorkflowCatalog.SalesCanConfirm(order.Status))
        {
            moves.Add(new FlowMove("confirmed", UiText.T("Confirm order"), FlowAction.Confirm));
        }

        if (CanReserveSales
            && hasBackorder
            && WorkflowCatalog.SalesCanReserve(order.Status))
        {
            var reserveTarget = WorkflowCatalog.SalesReserveTarget(order.Status, stage);
            moves.Add(new FlowMove(reserveTarget, UiText.T("Reserve stock"), FlowAction.Reserve));
        }

        if (canDeliverSales
            && hasReserved
            && WorkflowCatalog.SalesCanShip(order.Status))
        {
            moves.Add(new FlowMove("delivered", UiText.T("Ship order"), FlowAction.Ship));
        }

        if (canCancel)
        {
            moves.Add(new FlowMove("ended", UiText.T("Cancel order"), FlowAction.Cancel));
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
            "delivered" => (UiText.T("{0}/{1} lines delivered", deliveredLines, totalLines), Fraction(deliveredLines, totalLines)),
            "invoiced" => (UiText.T("{0}/{1} lines invoiced", invoicedLines, totalLines), Fraction(invoicedLines, totalLines)),
            _ => (UiText.T("{0}/{1} lines covered", coveredLines, totalLines), Fraction(coveredLines, totalLines))
        };

        return new FlowCard(
            FlowKind.Sales,
            order.Id,
            order.Version,
            order.OrderNumber,
            PartnerName(order.CustomerId),
            UiText.T("Sales order"),
            order.Status,
            stage,
            WorkflowCatalog.ToneOf(stage),
            Display.Money(order.TotalAmount),
            UiText.T("Due {0}", Date(order.RequestedDeliveryDate)),
            order.RequestedDeliveryDate,
            totalLines == 0 ? "" : progressLabel,
            progress,
            $"/sales/orders?entity={order.LegalEntityId}&order={order.Id}",
            moves.Count > 0 ? null : NextHintFor(stage),
            Chains.CanRunSalesChain(order) ? UiText.T("Fulfil order") : null,
            moves);
    }

    private FlowCard PurchaseCard(PurchaseOrder order)
    {
        var moves = new List<FlowMove>();
        var stage = WorkflowCatalog.StageKeyFor(WorkflowCatalog.ProcureToPayBoard, order.Status);
        var selfBlocked = order.CreatedBy == Session.UserId
            && WorkflowCatalog.ProcurementSubmittedOrPendingApproval(order.Status);
        var issued = WorkflowCatalog.ProcurementInIssueStep(order.Status);
        var canCancel = CanCancelProcurement
            && WorkflowCatalog.ProcurementCanCancel(order.Status, CanIssueProcurement);
        var hasOutstanding = order.Lines.Any(line => line.RemainingQuantity.Amount > 0);

        if (CanManageProcurement && WorkflowCatalog.ProcurementCanSubmit(order.Status))
        {
            moves.Add(new FlowMove("approval", UiText.T("Submit order"), FlowAction.Submit));
        }

        if (CanIssueProcurement && issued && !selfBlocked)
        {
            moves.Add(new FlowMove("issued", UiText.T("Issue order"), FlowAction.Issue));
        }

        if (CanRejectProcurement
            && !selfBlocked
            && WorkflowCatalog.ProcurementSubmittedOrPendingApproval(order.Status))
        {
            moves.Add(new FlowMove("draft", UiText.T("Reject order"), FlowAction.Reject));
        }

        if (CanReceiveProcurement
            && WorkflowCatalog.ProcurementCanReceive(order.Status)
            && order.Lines.Any(line => line.RemainingQuantity.Amount > 0))
        {
            moves.Add(new FlowMove("received", UiText.T("Receive goods"), FlowAction.Receive));
        }

        if (CanCloseProcurement && WorkflowCatalog.ProcurementCanClose(order.Status, hasOutstanding))
        {
            moves.Add(new FlowMove("closed", UiText.T("Close order"), FlowAction.Close));
        }

        if (canCancel)
        {
            moves.Add(new FlowMove("ended", UiText.T("Cancel order"), FlowAction.Cancel));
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
                ? UiText.T("{0}/{1} {2} received", Number(receivedTotal), Number(orderedTotal), uoms[0])
                : UiText.T("{0}/{1} lines fully received", receivedLines, totalLines);
        var progress = singleUom
            ? (orderedTotal <= 0 ? 0 : Math.Clamp((double)(receivedTotal / orderedTotal), 0, 1))
            : Fraction(receivedLines, totalLines);

        var chainLabel = Chains.CanRunPurchaseChain(order)
            ? WorkflowCatalog.ProcurementInIssueStep(order.Status)
                ? UiText.T("Issue & receive")
                : UiText.T("Receive all")
            : null;

        var hint = WorkflowCatalog.ProcurementCanSubmit(order.Status)
            ? moves.Count > 0 ? null : UiText.T("Submit the order in Procurement.")
            : selfBlocked
                ? UiText.T("Awaiting another approver to issue.")
                : moves.Count > 0 ? null : NextHintFor(stage);

        return new FlowCard(
            FlowKind.Procurement,
            order.Id,
            order.Version,
            order.DocumentNumber,
            PartnerName(order.SupplierId),
            UiText.T("Purchase order"),
            order.Status,
            stage,
            WorkflowCatalog.ToneOf(stage),
            Display.Money(order.OrderedTotal),
            UiText.T("Promised {0}", Date(order.PromisedDate)),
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

        if (CanReleaseProduction && WorkflowCatalog.ProductionCanRelease(order.Status))
        {
            moves.Add(new FlowMove("released", UiText.T("Release order"), FlowAction.Release));
        }

        if (CanManageProduction
            && WorkflowCatalog.ProductionIsReleased(order.Status))
        {
            moves.Add(new FlowMove("running", UiText.T("Run production"), FlowAction.Run));
        }

        if (CanCompleteProduction && WorkflowCatalog.ProductionIsInProgress(order.Status))
        {
            moves.Add(new FlowMove("completed", UiText.T("Complete order"), FlowAction.Complete));
        }

        if (CanCloseProduction && WorkflowCatalog.ProductionIsCompleted(order.Status))
        {
            moves.Add(new FlowMove("closed", UiText.T("Close order"), FlowAction.Close));
        }

        var executed = order.OutputQuantity.Amount > 0
            || order.MaterialRequirements.Any(material => material.ConsumedQuantity.Amount > 0);

        if (CanCancelProduction && !executed && WorkflowCatalog.ProductionCanCancel(order.Status))
        {
            moves.Add(new FlowMove("ended", UiText.T("Cancel order"), FlowAction.Cancel));
        }

        var planned = order.PlannedQuantity.Amount;
        var output = order.OutputQuantity.Amount;
        var stage = WorkflowCatalog.StageKeyFor(WorkflowCatalog.PlanToProduceBoard, order.Status);
        var hint = WorkflowCatalog.ProductionIsOnHold(order.Status)
            ? UiText.T("This order is on hold. Open Manufacturing to review it.")
            : moves.Count > 0 ? null : NextHintFor(stage);
        var chainLabel = Chains.CanRunProductionChain(order)
            ? UiText.T("Run order")
            : null;

        return new FlowCard(
            FlowKind.Manufacturing,
            order.Id,
            order.Version,
            order.OrderNumber,
            ItemName(order.OutputItemId),
            UiText.T("Production order"),
            order.Status,
            stage,
            WorkflowCatalog.ToneOf(stage),
            Display.Quantity(order.PlannedQuantity),
            UiText.T("Finish {0}", Date(order.PlannedFinish)),
            order.PlannedFinish,
            planned <= 0 ? "" : UiText.T("{0} of {1}", Display.Quantity(order.OutputQuantity), Display.Quantity(order.PlannedQuantity)),
            planned <= 0 ? 0 : Math.Clamp((double)(output / planned), 0, 1),
            $"/manufacturing/orders?entity={order.LegalEntityId}&order={order.Id}",
            hint,
            chainLabel,
            moves);
    }

    private string? NextHintFor(string stageKey) => CurrentBoard switch
    {
        WorkflowCatalog.ProcureToPayBoard => stageKey switch
        {
            "approval" => UiText.T("An approver must issue or reject this order."),
            "issued" or "receiving" => UiText.T("Post a goods receipt in Procurement."),
            "received" => UiText.T("Close the order in Procurement."),
            _ => null
        },
        WorkflowCatalog.PlanToProduceBoard => stageKey switch
        {
            "planned" => UiText.T("Release the order in Manufacturing."),
            "released" => UiText.T("Report progress in Manufacturing."),
            "running" => UiText.T("Complete the order in Manufacturing."),
            "completed" => UiText.T("Close the order in Manufacturing."),
            _ => null
        },
        _ => stageKey switch
        {
            "draft" => UiText.T("Confirm the order in Sales."),
            "confirmed" => UiText.T("Reserve stock from Sales or the Flow board."),
            "reserved" => UiText.T("Deliver from Sales to move this order on."),
            "partially_delivered" => UiText.T("Reserve or ship the remaining quantity in Sales."),
            "partially_invoiced" => UiText.T("Finish deliveries and invoice requests in Sales."),
            "delivered" => UiText.T("Review or retry the invoice request in Sales."),
            "invoiced" or "completed" => UiText.T("Open Sales to review this order."),
            _ => null
        }
    };

    private string PartnerName(Guid partnerId) =>
        _partners.FirstOrDefault(partner => partner.Id == partnerId)?.Name ?? UiText.T("Unknown partner");

    private string ItemName(Guid itemId) =>
        _items.FirstOrDefault(item => item.Id == itemId)?.Name ?? UiText.T("Unknown item");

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
        MoveTo(column) is { } move ? UiText.T("Drop to {0}", move.Label.ToLowerInvariant()) : null;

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
            ? UiText.T("Cancelling releases the remaining work. A reason is recorded in the audit trail and is required here.")
            : card.Kind == FlowKind.Sales
                ? UiText.T("Cancelling releases the remaining work. A reason is recorded in the audit trail when you give one.")
                : UiText.T("Cancelling releases the remaining quantity and closes the order.");

        _dialog = new FlowDialog(
            card,
            move,
            false,
            UiText.T("Cancel {0}?", card.Number),
            prompt,
            reasonRequired,
            showReason,
            UiText.T("Cancel document"));
    }

    private void OpenRejectDialog(FlowCard card, FlowMove move)
    {
        _dialogReason = "";
        _dialogError = null;
        _dialog = new FlowDialog(
            card,
            move,
            false,
            UiText.T("Reject {0}?", card.Number),
            UiText.T("Rejecting returns this purchase order to Draft with a reason recorded in the audit trail."),
            true,
            true,
            UiText.T("Reject order"));
    }

    private void OpenCreditDialog(FlowCard card, FlowMove move, ApiProblem problem)
    {
        _dialogReason = "";
        _dialogError = null;
        _dialog = new FlowDialog(
            card,
            move,
            true,
            UiText.T("Credit check blocked {0}", card.Number),
            UiText.T("{0} Record a credit override reason to continue; the override is audited against your account.", problem.Detail),
            true,
            true,
            UiText.T("Override and confirm"));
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
            _dialogError = UiText.T("Enter a reason before continuing.");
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
        var placement = current is null ? UiText.T("the next stage") : Display.Label(current.Status);
        ShowToast(move.Action == FlowAction.Confirm && reason is not null
            ? UiText.T("{0} moved to {1} with a credit override reason.", card.Number, placement)
            : UiText.T("{0} moved to {1}.", card.Number, placement), current?.OpenHref);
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
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", UiText.T("That action does not apply to a sales order."), 400, new Dictionary<string, string>());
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
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", UiText.T("That action does not apply to a purchase order."), 400, new Dictionary<string, string>());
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
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", UiText.T("That action does not apply to a production order."), 400, new Dictionary<string, string>());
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
        if (_entityId is null || !_entities.Any(entity => entity.Id == _entityId))
        {
            _entityId = await ResolveEntityAsync();
        }

        Scope.Remember(_entityId);
        SyncEntityQuery();
        ClearBoard();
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

    private async Task ReportChainStepAsync(ChainStepResult step)
    {
        _chainProgress = _chainProgress.Any(result => string.Equals(result.Key, step.Key, StringComparison.Ordinal))
            ? _chainProgress.Select(result => string.Equals(result.Key, step.Key, StringComparison.Ordinal) ? step : result).ToArray()
            : [.. _chainProgress, step];

        if (step.State == ChainStepState.Done)
        {
            await LoadBoardAsync();
        }

        await InvokeAsync(StateHasChanged);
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
                OpenCreditDialog(fresh, new FlowMove("confirmed", UiText.T("Confirm order"), FlowAction.Confirm), problem);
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
        Scope.Changed -= HandleScopeChanged;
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