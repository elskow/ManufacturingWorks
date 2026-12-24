using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Returns;

public partial class ProcurementReturnsPanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter] public Guid? OrderPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private ApiProblem? _pageProblem;
    private string? _success;

    private List<Warehouse> _warehouses = [];
    private List<Item> _items = [];
    private List<PurchaseOrder> _orders = [];
    private List<PurchaseReturn> _returns = [];

    private bool _canReturnManage => Session.HasPermission("procurement.return.manage");

    private List<Warehouse> WarehousesForEntity =>
        _warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code).ToList();

    private List<PurchaseOrder> ReturnableOrders =>
        _orders.Where(x => x.Status is "issued" or "partially_received" or "fully_received").OrderBy(x => x.DocumentNumber).ToList();

    private IReadOnlyDictionary<Guid, decimal> ReturnedByLine =>
        _returns
            .GroupBy(x => x.PurchaseOrderLineId)
            .ToDictionary(group => group.Key, group => group.Sum(x => x.Quantity.Amount));

    protected override async Task OnInitializedAsync()
    {
        var items = await Api.GetAllAsync<Item>("items");
        var warehouses = await Api.GetAllAsync<Warehouse>("warehouses");
        var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={EntityId}");
        var returns = await Api.GetAllAsync<PurchaseReturn>($"purchase-returns?legalEntityId={EntityId}");

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _pageProblem = warehouses.Problem;
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!returns.Ok || returns.Value is null)
        {
            _pageProblem = returns.Problem;
            return;
        }

        _items = items.Value;
        _warehouses = warehouses.Value;
        _orders = orders.Value;
        _returns = returns.Value;
    }

    private async Task LoadAsync()
    {
        var entityId = EntityId;
        _pageProblem = null;
        _orders = [];
        _returns = [];

        var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");
        var returns = await Api.GetAllAsync<PurchaseReturn>($"purchase-returns?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!returns.Ok || returns.Value is null)
        {
            _pageProblem = returns.Problem;
            return;
        }

        _orders = orders.Value;
        _returns = returns.Value;
    }

    private async Task ReturnCreatedAsync(PurchaseReturn purchaseReturn)
    {
        _success = UiText.T("Purchase return {0} created.", purchaseReturn.DocumentNumber);
        await LoadAsync();
    }

    private string OrderNumber(Guid orderId) =>
        _orders.FirstOrDefault(x => x.Id == orderId)?.DocumentNumber ?? ShortId(orderId);

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
