using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.SupplierPerformance;

public partial class SupplierPerformancePanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<BusinessPartner> _suppliers = [];
    private List<Item> _items = [];
    private List<PurchaseOrder> _orders = [];

    private DeliveryPerformance? _performance;
    private bool _performanceBusy;
    private Guid? _performanceSupplierId;
    private string _performanceFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(-3)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _performanceTo = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private IEnumerable<BusinessPartner> Suppliers =>
        _suppliers.Where(x => x.IsActive && x.IsSupplier).OrderBy(x => x.Code, StringComparer.Ordinal);

    protected override async Task OnInitializedAsync()
    {
        var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");
        var items = await Api.GetAllAsync<Item>("items");
        var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={EntityId}");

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

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        _suppliers = partners.Value;
        _items = items.Value;
        _orders = orders.Value;
    }

    private async Task LoadPerformanceAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_performanceSupplierId is not { } supplierId || _performanceBusy)
        {
            return;
        }

        _performanceBusy = true;

        var path = $"suppliers/{supplierId}/delivery-performance?legalEntityId={EntityId}";

        if (!string.IsNullOrWhiteSpace(_performanceFrom))
        {
            path += $"&from={_performanceFrom}";
        }

        if (!string.IsNullOrWhiteSpace(_performanceTo))
        {
            path += $"&to={_performanceTo}";
        }

        var result = await Api.GetAsync<DeliveryPerformance>(path);

        _performanceBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _performance = result.Value;
    }

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string SupplierLabel(Guid supplierId)
    {
        var supplier = _suppliers.FirstOrDefault(x => x.Id == supplierId);
        return supplier is null ? ShortId(supplierId) : $"{supplier.Code} · {supplier.Name}";
    }

    private string OrderNumber(Guid orderId) =>
        _orders.FirstOrDefault(x => x.Id == orderId)?.DocumentNumber ?? ShortId(orderId);

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
