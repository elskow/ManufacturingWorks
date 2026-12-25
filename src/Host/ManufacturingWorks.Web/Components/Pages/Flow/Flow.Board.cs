using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow
{
    private string CurrentBoard => WorkflowCatalog.ResolveBoard(Board);

    private DateOnly Today
    {
        get
        {
            var zone = CurrentZone;

            return zone is null
                ? DateOnly.FromDateTime(DateTime.UtcNow)
                : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        }
    }

    private TimeZoneInfo? CurrentZone
    {
        get
        {
            if (_zoneCache is { } cached && cached.EntityId == _entityId) return cached.Zone;

            var zone = ResolveZone(_entities.FirstOrDefault(entity => entity.Id == _entityId)?.TimeZone);
            _zoneCache = (_entityId, zone);
            return zone;
        }
    }

    private static TimeZoneInfo? ResolveZone(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(name);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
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
        WorkflowCatalog.ProcureToPayBoard => UiText.T(
            "Move purchase orders from approval through goods receipt and closing."),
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
        "FLOW_QUALITY_HOLD" => _entityId is { } entityId
            ? $"/quality/inspections?entity={entityId}"
            : "/quality/inspections",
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

    private IReadOnlyList<FlowCard> AllCards
    {
        get
        {
            EnsureAllCards();
            return _allCards;
        }
    }

    private IReadOnlyList<FlowCard> Cards
    {
        get
        {
            EnsureCards();
            return _cards;
        }
    }

    private int VisibleCardTotal
    {
        get
        {
            EnsureCards();
            return _visibleCardTotal;
        }
    }

    private int EndedCount
    {
        get
        {
            EnsureCards();
            return _endedCount;
        }
    }

    private int OverdueCount
    {
        get
        {
            EnsureCards();
            return _overdueCount;
        }
    }

    private void EnsureAllCards()
    {
        if (_allCardsVersion == _boardVersion
            && string.Equals(_allCardsBoard, CurrentBoard, StringComparison.Ordinal))
            return;

        _allCards = CurrentBoard switch
        {
            WorkflowCatalog.ProcureToPayBoard => _purchaseOrders.Select(PurchaseCard).OrderBy(card => card.SortDate)
                .ToArray(),
            WorkflowCatalog.PlanToProduceBoard => _productionOrders.Select(ProductionCard).OrderBy(card => card.SortDate)
                .ToArray(),
            _ => _salesOrders.Select(SalesCard).OrderBy(card => card.SortDate).ToArray()
        };
        _allCardsVersion = _boardVersion;
        _allCardsBoard = CurrentBoard;
    }

    private void EnsureCards()
    {
        EnsureAllCards();

        var today = Today;
        var showEnded = ShowEndedColumn;

        if (_cardsVersion == _boardVersion
            && string.Equals(_cardsBoard, CurrentBoard, StringComparison.Ordinal)
            && _cardsEntityId == _entityId
            && string.Equals(_cardsSearch, _search, StringComparison.Ordinal)
            && _cardsOverdueOnly == _overdueOnly
            && _cardsShowEnded == showEnded
            && _cardsToday == today)
            return;

        var query = _search.Trim();
        var matches = new List<FlowCard>(_allCards.Count);
        var visibleTotal = 0;
        var ended = 0;
        var overdue = 0;

        foreach (var card in _allCards)
        {
            var isEnded = string.Equals(card.StageKey, "ended", StringComparison.Ordinal);
            var isOverdue = IsOverdue(card, today);
            var visible = showEnded || !isEnded;

            if (isEnded) ended++;
            if (isOverdue) overdue++;
            if (!visible) continue;

            visibleTotal++;

            if (_overdueOnly && !isOverdue) continue;
            if (query.Length > 0
                && !card.Number.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !card.Party.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            matches.Add(card);
        }

        _cards = matches;
        _visibleCardTotal = visibleTotal;
        _endedCount = ended;
        _overdueCount = overdue;
        _cardsVersion = _boardVersion;
        _cardsBoard = CurrentBoard;
        _cardsEntityId = _entityId;
        _cardsSearch = _search;
        _cardsOverdueOnly = _overdueOnly;
        _cardsShowEnded = showEnded;
        _cardsToday = today;
    }

    private void InvalidateBoardCache()
    {
        _boardVersion++;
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

    private IReadOnlyList<FlowCard> CardsFor(FlowColumn column)
    {
        return Cards.Where(card => string.Equals(card.StageKey, column.Key, StringComparison.Ordinal)).ToArray();
    }

    private bool IsOverdue(FlowCard card)
    {
        return IsOverdue(card, Today);
    }

    private static bool IsOverdue(FlowCard card, DateOnly today)
    {
        return card.Tone is not ("done" or "ended") && card.SortDate < today;
    }

    private static bool ShouldShowStatusTag(FlowColumn column, FlowCard card)
    {
        return !string.Equals(UiText.T(column.Label), Display.Label(card.Status), StringComparison.OrdinalIgnoreCase);
    }

    private void OpenCard(FlowCard card)
    {
        _openMenuKey = null;
        Nav.NavigateTo(card.OpenHref);
    }

    private void HandleCardKeyDown(KeyboardEventArgs e, FlowCard card)
    {
        if (e.Key == "Enter") OpenCard(card);
    }

    private void ToggleCardMenu(string key)
    {
        _openMenuKey = string.Equals(_openMenuKey, key, StringComparison.Ordinal) ? null : key;
    }

    private void CloseCardMenu()
    {
        _openMenuKey = null;
    }

    private string? NextHintFor(string stageKey)
    {
        return CurrentBoard switch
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
    }

    private string PartnerName(Guid partnerId)
    {
        return _partners.FirstOrDefault(partner => partner.Id == partnerId)?.Name ?? UiText.T("Unknown partner");
    }

    private string ItemName(Guid itemId)
    {
        return _items.FirstOrDefault(item => item.Id == itemId)?.Name ?? UiText.T("Unknown item");
    }

    private static string Date(DateOnly date)
    {
        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static double Fraction(int done, int total)
    {
        return total == 0 ? 0 : (double)done / total;
    }

    private static string Number(decimal value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private async Task EntityChangedAsync()
    {
        if (_entityId is null || !_entities.Any(entity => entity.Id == _entityId))
            _entityId = await ResolveEntityAsync();

        Scope.Remember(_entityId);
        SyncEntityQuery();
        ClearBoard();
        await LoadBoardAsync();
    }

    private void SyncEntityQuery()
    {
        var target = Nav.GetUriWithQueryParameter("entity", _entityId?.ToString());

        if (!string.Equals(target, Nav.Uri, StringComparison.Ordinal)) Nav.NavigateTo(target, replace: true);
    }

    private async Task RefreshAsync()
    {
        _actionProblem = null;
        _failedCard = null;
        await LoadBoardAsync();
    }

    private void ClearSearch()
    {
        _search = "";
    }

    private void ClearFilters()
    {
        _search = "";
        _overdueOnly = false;
    }
}