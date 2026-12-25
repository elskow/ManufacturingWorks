using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow
{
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

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static double Fraction(int done, int total) => total == 0 ? 0 : (double)done / total;

    private static string Number(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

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

}
